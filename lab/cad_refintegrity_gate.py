#!/usr/bin/env python3

from __future__ import annotations

import json
import sys
from collections import Counter
from typing import Any, Dict, List, Optional, Set, Tuple


from places import ROOT
_ROUTER_HOME = str(ROOT)

REFINTEGRITY_SCHEMA_ID = "autocad_mcp.cad_refintegrity_gate.v1"
IR_SCHEMA_ID = "autocad_mcp.dwg_graph_ir.v1"

_JSON_ENCODING = "utf-8-sig"

DEFAULT_GEOMETRY_TOLERANCE = 1e-6

_CATEGORIES: Tuple[str, ...] = (
    "hatch_boundary", "field_object", "group_member", "dictionary_entry",
)


def load_ir(path) -> Dict[str, Any]:
    with open(path, "r", encoding=_JSON_ENCODING) as fh:
        return json.load(fh)


def _canonical(value: Any) -> Any:
    if isinstance(value, dict):
        return tuple(sorted((k, _canonical(v)) for k, v in value.items()))
    if isinstance(value, (list, tuple)):
        return tuple(_canonical(v) for v in value)
    return value


def _quantize(value: Any, tol: float) -> Any:
    if isinstance(value, bool) or tol <= 0:
        return value
    if isinstance(value, (int, float)):
        return round(value / tol)
    if isinstance(value, dict):
        return {k: _quantize(v, tol) for k, v in value.items()}
    if isinstance(value, (list, tuple)):
        return [_quantize(v, tol) for v in value]
    return value


def _fingerprint_geometry_payload(geometry: Any) -> Any:
    if not isinstance(geometry, dict):
        return geometry
    geom = dict(geometry)
    loops = geom.get("loops")
    if isinstance(loops, list):
        geom["loops"] = [
            ({k: v for k, v in loop.items() if k != "boundary_handles"}
             if isinstance(loop, dict) else loop)
            for loop in loops
        ]
    return geom


def _geometry_fingerprint(entity: Dict[str, Any], tol: float) -> Tuple[Any, Any, Any]:
    geom_key = _canonical(_quantize(_fingerprint_geometry_payload(entity.get("geometry")), tol))
    return (entity.get("dxf_name"), entity.get("layer"), geom_key)


def _index_by_handle(records: Any) -> Dict[str, Dict[str, Any]]:
    out: Dict[str, Dict[str, Any]] = {}
    if not isinstance(records, list):
        return out
    for rec in records:
        if isinstance(rec, dict) and isinstance(rec.get("handle"), str) and rec["handle"]:
            out[rec["handle"]] = rec
    return out


def _build_indexes(ir: Dict[str, Any]) -> Dict[str, Dict[str, Dict[str, Any]]]:
    return {
        "entities": _index_by_handle(ir.get("entities")),
        "groups": _index_by_handle(ir.get("groups")),
        "dictionaries": _index_by_handle(ir.get("dictionaries")),
        "xrecords": _index_by_handle(ir.get("xrecords")),
        "fields": _index_by_handle(ir.get("fields")),
    }


def _group_identity(idx: Dict[str, Dict[str, Any]], grp: Dict[str, Any],
                    tol: float, seen: Set[str]) -> Tuple[Any, ...]:
    if not grp.get("anonymous") and grp.get("name"):
        return ("group", grp["name"])
    member_ids = []
    for mh in grp.get("members") or []:
        mid = _resolve_object_identity(idx, mh, tol, seen)
        member_ids.append(mid if mid is not None else ("unresolved", mh))
    return ("group_anonymous", grp.get("name"), tuple(sorted(member_ids, key=repr)))


def _dictionary_identity(idx: Dict[str, Dict[str, Any]], rec: Dict[str, Any],
                         tol: float, seen: Set[str]) -> Tuple[Any, ...]:
    if rec.get("name"):
        return ("dictionary", rec["name"])
    entry_sigs = []
    for entry in rec.get("entries") or []:
        if not isinstance(entry, dict):
            continue
        tgt_id = _resolve_object_identity(idx, entry.get("value_handle"), tol, seen)
        entry_sigs.append((entry.get("key"),
                           tgt_id if tgt_id is not None else ("unresolved", entry.get("value_handle"))))
    return ("dictionary_anonymous", tuple(sorted(entry_sigs, key=repr)))


def _resolve_object_identity(idx: Dict[str, Dict[str, Any]], handle: Optional[str],
                             tol: float, seen: Optional[Set[str]] = None) -> Optional[Tuple[Any, ...]]:
    if not handle:
        return None
    if seen is None:
        seen = set()
    if handle in seen:
        return ("cycle", handle)
    seen = seen | {handle}

    ent = idx["entities"].get(handle)
    if ent is not None:
        return ("entity",) + _geometry_fingerprint(ent, tol)

    grp = idx["groups"].get(handle)
    if grp is not None:
        return _group_identity(idx, grp, tol, seen)

    rec = idx["dictionaries"].get(handle)
    if rec is not None:
        return _dictionary_identity(idx, rec, tol, seen)

    xr = idx["xrecords"].get(handle)
    if xr is not None:
        owner_id = _resolve_object_identity(idx, xr.get("owner_handle"), tol, seen)
        return ("xrecord", xr.get("dictionary"), xr.get("key"), owner_id)

    fld = idx["fields"].get(handle)
    if fld is not None:
        host_id = _resolve_object_identity(idx, fld.get("host_handle"), tol, seen)
        return ("field", host_id)

    return None


def _hatch_boundary_edges(ir: Dict[str, Any], idx: Dict[str, Dict[str, Any]],
                          tol: float) -> List[Dict[str, Any]]:
    edges: List[Dict[str, Any]] = []
    for ent in ir.get("entities") or []:
        if not isinstance(ent, dict):
            continue
        geom = ent.get("geometry") or {}
        if geom.get("kind") != "hatch":
            continue
        source_id = ("entity",) + _geometry_fingerprint(ent, tol)
        label = "HATCH:%s" % ent.get("handle")
        for li, loop in enumerate(geom.get("loops") or []):
            if not isinstance(loop, dict) or not loop.get("associative"):
                continue
            for bi, bh in enumerate(loop.get("boundary_handles") or []):
                edges.append({
                    "category": "hatch_boundary",
                    "source_id": source_id,
                    "source_label": label,
                    "target_handle": bh,
                    "context": {"loop_index": li, "boundary_index": bi},
                })
    return edges


def _field_object_edges(ir: Dict[str, Any], idx: Dict[str, Dict[str, Any]],
                        tol: float) -> List[Dict[str, Any]]:
    edges: List[Dict[str, Any]] = []
    for i, rec in enumerate(ir.get("fields") or []):
        if not isinstance(rec, dict):
            continue
        host_handle = rec.get("host_handle")
        source_id = _resolve_object_identity(idx, host_handle, tol)
        label = "FIELD-HOST:%s" % host_handle
        for ti, th in enumerate(rec.get("referenced_handles") or []):
            edges.append({
                "category": "field_object",
                "source_id": source_id,
                "source_label": label,
                "target_handle": th,
                "context": {"field_index": i, "field_handle": rec.get("handle"), "ref_index": ti},
            })
    return edges


def _group_member_edges(ir: Dict[str, Any], idx: Dict[str, Dict[str, Any]],
                        tol: float) -> List[Dict[str, Any]]:
    edges: List[Dict[str, Any]] = []
    for grp in ir.get("groups") or []:
        if not isinstance(grp, dict):
            continue
        source_id = _group_identity(idx, grp, tol, set())
        label = "GROUP:%s" % (grp.get("name") or grp.get("handle"))
        for mi, mh in enumerate(grp.get("members") or []):
            edges.append({
                "category": "group_member",
                "source_id": source_id,
                "source_label": label,
                "target_handle": mh,
                "context": {"member_index": mi},
            })
    return edges


def _dictionary_entry_edges(ir: Dict[str, Any], idx: Dict[str, Dict[str, Any]],
                            tol: float) -> List[Dict[str, Any]]:
    edges: List[Dict[str, Any]] = []
    for rec in ir.get("dictionaries") or []:
        if not isinstance(rec, dict):
            continue
        source_id = _dictionary_identity(idx, rec, tol, set())
        label = "DICTIONARY:%s" % (rec.get("name") or rec.get("handle"))
        for ei, entry in enumerate(rec.get("entries") or []):
            if not isinstance(entry, dict):
                continue
            edges.append({
                "category": "dictionary_entry",
                "source_id": source_id,
                "source_label": label,
                "target_handle": entry.get("value_handle"),
                "context": {"entry_index": ei, "entry_key": entry.get("key")},
            })
    return edges


def _all_edges(ir: Dict[str, Any], idx: Dict[str, Dict[str, Any]],
               tol: float) -> List[Dict[str, Any]]:
    return (_hatch_boundary_edges(ir, idx, tol)
           + _field_object_edges(ir, idx, tol)
           + _group_member_edges(ir, idx, tol)
           + _dictionary_entry_edges(ir, idx, tol))


def check_reference_integrity(pre_ir: Dict[str, Any], post_ir: Dict[str, Any],
                              geometry_tolerance: float = DEFAULT_GEOMETRY_TOLERANCE
                              ) -> Dict[str, Any]:
    tol = geometry_tolerance
    pre_idx = _build_indexes(pre_ir or {})
    post_idx = _build_indexes(post_ir or {})

    pre_edges = _all_edges(pre_ir or {}, pre_idx, tol)
    post_edges = _all_edges(post_ir or {}, post_idx, tol)

    pre_groups: Dict[Tuple[str, Any], List[Dict[str, Any]]] = {}
    for e in pre_edges:
        pre_groups.setdefault((e["category"], e["source_id"]), []).append(e)

    post_multiset_by_source: Dict[Tuple[str, Any], "Counter[Any]"] = {}
    for e in post_edges:
        tgt_id = _resolve_object_identity(post_idx, e["target_handle"], tol)
        key = (e["category"], e["source_id"])
        post_multiset_by_source.setdefault(key, Counter())[tgt_id] += 1

    per_category: Dict[str, Dict[str, int]] = {
        cat: {"checked": 0, "matched": 0, "failed": 0, "unverifiable": 0}
        for cat in _CATEGORIES
    }
    violations: List[Dict[str, Any]] = []
    warnings: List[str] = []

    for (cat, source_id), edges in sorted(pre_groups.items(), key=lambda kv: repr(kv[0])):
        slot = per_category[cat]

        if source_id is None:
            slot["unverifiable"] += len(edges)
            warnings.append(
                "%s: %d reference(s) whose SOURCE (%s) could not be resolved to "
                "a known object in the pre-regen IR" % (cat, len(edges), edges[0]["source_label"]))
            continue

        pre_multiset: "Counter[Any]" = Counter()
        target_handles_by_id: Dict[Any, List[str]] = {}
        unresolved_targets: List[str] = []
        for e in edges:
            tgt_id = _resolve_object_identity(pre_idx, e["target_handle"], tol)
            if tgt_id is None:
                unresolved_targets.append(e["target_handle"])
                continue
            pre_multiset[tgt_id] += 1
            target_handles_by_id.setdefault(tgt_id, []).append(e["target_handle"])

        if unresolved_targets:
            slot["unverifiable"] += len(unresolved_targets)
            warnings.append(
                "%s: source %s references %d target handle(s) unresolvable in "
                "the pre-regen IR: %s"
                % (cat, edges[0]["source_label"], len(unresolved_targets),
                   sorted(unresolved_targets)))

        checked = sum(pre_multiset.values())
        if checked == 0:
            continue
        slot["checked"] += checked

        post_multiset = post_multiset_by_source.get((cat, source_id), Counter())
        missing = pre_multiset - post_multiset
        matched = checked - sum(missing.values())
        slot["matched"] += matched

        if missing:
            slot["failed"] += sum(missing.values())
            violations.append({
                "category": cat,
                "source_label": edges[0]["source_label"],
                "source_id": repr(source_id),
                "expected_target_handles_pre": sorted(
                    h for tid in missing for h in target_handles_by_id.get(tid, [])),
                "missing_target_ids": [repr(k) for k in sorted(missing, key=repr)],
                "post_target_ids_seen": [repr(k) for k in sorted(post_multiset, key=repr)],
                "detail": ("post-regen counterpart of %s does not reference the "
                          "geometrically-corresponding target for %d of %d "
                          "checked reference(s)"
                          % (edges[0]["source_label"], sum(missing.values()), checked)),
            })

    total_checked = sum(c["checked"] for c in per_category.values())
    total_failed = sum(c["failed"] for c in per_category.values())
    total_unverifiable = sum(c["unverifiable"] for c in per_category.values())

    if total_checked == 0 and total_unverifiable == 0:
        status = "skipped"
    elif total_checked == 0:
        status = "blocked"
    elif total_failed > 0:
        status = "fail"
    else:
        status = "pass"

    return {
        "schema": REFINTEGRITY_SCHEMA_ID,
        "status": status,
        "geometry_tolerance": tol,
        "categories": per_category,
        "summary": {
            "checked": total_checked,
            "matched": total_checked - total_failed,
            "failed": total_failed,
            "unverifiable": total_unverifiable,
        },
        "violations": violations,
        "warnings": warnings,
    }


def reference_integrity_ok(pre_ir: Dict[str, Any], post_ir: Dict[str, Any],
                           geometry_tolerance: float = DEFAULT_GEOMETRY_TOLERANCE) -> bool:
    return check_reference_integrity(pre_ir, post_ir, geometry_tolerance)["status"] != "fail"


def make_fixture_pre_ir() -> Dict[str, Any]:
    def _entity(handle: str, cls: str, dxf_name: str, layer: str,
               geometry: Dict[str, Any]) -> Dict[str, Any]:
        return {
            "handle": handle,
            "class": cls,
            "dxf_name": dxf_name,
            "owner_handle": "1F",
            "space": "model",
            "layer": layer,
            "bbox": [0.0, 0.0, 0.0, 0.0, 0.0, 0.0],
            "geometry": geometry,
            "source": {"extractor": "cad_refintegrity_gate.fixture", "decoded": True},
        }

    entities = [
        _entity("hE1", "AcDbCircle", "CIRCLE", "0",
               {"kind": "circle", "center": [5.0, 5.0, 0.0], "radius": 2.5}),
        _entity("hE2", "AcDbCircle", "CIRCLE", "0",
               {"kind": "circle", "center": [50.0, 50.0, 0.0], "radius": 1.0}),
        _entity("hE3", "AcDbLine", "LINE", "0",
               {"kind": "line", "start": [0.0, 0.0, 0.0], "end": [10.0, 0.0, 0.0]}),
        _entity("hE5", "AcDbMText", "MTEXT", "TEXT",
               {"kind": "mtext", "position": [1.0, 1.0, 0.0], "text": "Area = <field>"}),
        _entity("hHATCH", "AcDbHatch", "HATCH", "HATCH",
               {
                   "kind": "hatch",
                   "pattern_name": "SOLID",
                   "loops": [
                       {"associative": True, "loop_type": "polyline",
                        "boundary_handles": ["hE1"]},
                   ],
               }),
    ]

    fields = [
        {"handle": "hF1", "host_handle": "hE5", "referenced_handles": ["hE2"],
         "evaluator_id": "AcDb::ObjectValue"},
    ]

    groups = [
        {"handle": "hG1", "name": "DOORGROUP", "anonymous": False,
         "selectable": True, "members": ["hE1", "hE3"]},
    ]

    dictionaries = [
        {"handle": "hD1", "name": "ACAD_GROUP", "owner_handle": "0",
         "is_hard_owner": True,
         "entries": [{"key": "DOORGROUP", "value_handle": "hG1"}]},
    ]

    return {
        "schema": IR_SCHEMA_ID,
        "ir_version": "1.0.0",
        "coverage_level": "native_full",
        "source": {"dwg_name": "refintegrity_fixture.dwg", "format": "dwg"},
        "database": {},
        "symbol_tables": {"layers": [{"name": "0"}, {"name": "HATCH"}, {"name": "TEXT"}]},
        "entities": entities,
        "fields": fields,
        "groups": groups,
        "dictionaries": dictionaries,
        "diagnostics": {
            "entity_count": len(entities),
            "realized_entity_count": len(entities),
            "warnings": [],
            "errors": [],
            "coverage": {"sections_present": ["entities", "fields", "groups", "dictionaries"]},
        },
    }


_FIXTURE_REHANDLE_MAP: Dict[str, str] = {
    "hE1": "9F3", "hE2": "1A0", "hE3": "77C", "hE5": "5D9",
    "hHATCH": "E01", "hF1": "B44", "hG1": "C12", "hD1": "3E7",
}


def _rehandle(value: Any, rehandle_map: Dict[str, str]) -> Any:
    if isinstance(value, str) and value in rehandle_map:
        return rehandle_map[value]
    return value


def make_regenerated_ir(pre_ir: Dict[str, Any], *, break_category: Optional[str] = None,
                        rehandle_map: Optional[Dict[str, str]] = None) -> Dict[str, Any]:
    rehandle_map = rehandle_map or _FIXTURE_REHANDLE_MAP
    post = json.loads(json.dumps(pre_ir))

    for ent in post.get("entities", []):
        ent["handle"] = _rehandle(ent.get("handle"), rehandle_map)
        geom = ent.get("geometry") or {}
        if geom.get("kind") == "hatch":
            for loop in geom.get("loops") or []:
                loop["boundary_handles"] = [_rehandle(h, rehandle_map)
                                           for h in loop.get("boundary_handles") or []]

    for rec in post.get("fields", []):
        rec["handle"] = _rehandle(rec.get("handle"), rehandle_map)
        rec["host_handle"] = _rehandle(rec.get("host_handle"), rehandle_map)
        rec["referenced_handles"] = [_rehandle(h, rehandle_map)
                                    for h in rec.get("referenced_handles") or []]

    for grp in post.get("groups", []):
        grp["handle"] = _rehandle(grp.get("handle"), rehandle_map)
        grp["members"] = [_rehandle(h, rehandle_map) for h in grp.get("members") or []]

    for rec in post.get("dictionaries", []):
        rec["handle"] = _rehandle(rec.get("handle"), rehandle_map)
        for entry in rec.get("entries") or []:
            entry["value_handle"] = _rehandle(entry.get("value_handle"), rehandle_map)

    if break_category is None:
        return post
    if break_category not in _CATEGORIES:
        raise ValueError("unknown break_category %r (expected one of %s)"
                        % (break_category, _CATEGORIES))

    wrong = rehandle_map
    if break_category == "hatch_boundary":
        for ent in post["entities"]:
            geom = ent.get("geometry") or {}
            if geom.get("kind") == "hatch":
                geom["loops"][0]["boundary_handles"] = [wrong["hE2"]]
    elif break_category == "field_object":
        post["fields"][0]["referenced_handles"] = [wrong["hE1"]]
    elif break_category == "group_member":
        members = post["groups"][0]["members"]
        post["groups"][0]["members"] = [wrong["hE2"] if m == wrong["hE1"] else m
                                       for m in members]
    elif break_category == "dictionary_entry":
        post["dictionaries"][0]["entries"][0]["value_handle"] = wrong["hE1"]

    return post


def _selftest() -> int:
    print("== cad_refintegrity_gate self-demo (Rung-D) ==")
    pre = make_fixture_pre_ir()

    post_ok = make_regenerated_ir(pre, break_category=None)
    report_ok = check_reference_integrity(pre, post_ok)
    print("correct roundtrip        : status=%s checked=%d failed=%d"
         % (report_ok["status"], report_ok["summary"]["checked"], report_ok["summary"]["failed"]))
    correct_ok = report_ok["status"] == "pass" and report_ok["summary"]["failed"] == 0

    report_ok2 = check_reference_integrity(pre, post_ok)
    deterministic = (json.dumps(report_ok, sort_keys=True, ensure_ascii=False)
                    == json.dumps(report_ok2, sort_keys=True, ensure_ascii=False))
    print("determinism (re-run)     : %s" % deterministic)

    results: Dict[str, bool] = {}
    for cat in _CATEGORIES:
        post_bad = make_regenerated_ir(pre, break_category=cat)
        rep = check_reference_integrity(pre, post_bad)
        cat_ok = (rep["status"] == "fail"
                 and any(v["category"] == cat for v in rep["violations"]))
        results[cat] = cat_ok
        print("mis-rewired %-16s: status=%s violations=%d (%s)"
             % (cat, rep["status"], len(rep["violations"]),
                "detected" if cat_ok else "MISSED"))
        if cat == "hatch_boundary" and rep["violations"]:
            v0 = rep["violations"][0]
            print("  first violation        : %s" % v0["detail"])

    passed = correct_ok and deterministic and all(results.values())
    print("RESULT                    : %s" % ("PASS" if passed else "FAIL"))
    return 0 if passed else 1


def _main(argv: List[str]) -> int:
    import argparse

    parser = argparse.ArgumentParser(
        prog="cad_refintegrity_gate.py",
        description="Rung-D cross-object reference-integrity gate "
                    "(emits autocad_mcp.cad_refintegrity_gate.v1).")
    parser.add_argument("--pre", dest="pre", default=None,
                       help="path to the pre-regen autocad_mcp.dwg_graph_ir.v1 document")
    parser.add_argument("--post", dest="post", default=None,
                       help="path to the post-regen autocad_mcp.dwg_graph_ir.v1 document")
    parser.add_argument("--tol", dest="tol", type=float, default=DEFAULT_GEOMETRY_TOLERANCE,
                       help="geometry tolerance (COMPARETOLERANCE analog)")
    parser.add_argument("--out", dest="out", default=None,
                       help="write the report JSON to this path (else stdout)")
    args = parser.parse_args(argv)

    if not args.pre or not args.post:
        return _selftest()

    pre_ir = load_ir(args.pre)
    post_ir = load_ir(args.post)
    report = check_reference_integrity(pre_ir, post_ir, geometry_tolerance=args.tol)
    text = json.dumps(report, ensure_ascii=False, indent=2)
    if args.out:
        with open(args.out, "w", encoding="utf-8") as fh:
            fh.write(text)
        print("wrote %s (status=%s)" % (args.out, report["status"]))
    else:
        print(text)
    return 0 if report["status"] in ("pass", "skipped") else 1


if __name__ == "__main__":
    sys.exit(_main(sys.argv[1:]))
