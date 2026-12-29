#!/usr/bin/env python3
from __future__ import annotations

import argparse
import hashlib
import importlib
import json
import os
import sys
import time
from collections import Counter, defaultdict
from typing import Any, Callable, Dict, List, Optional, Set, Tuple

from places import LAB, ROOT
from patch_ops import copies
import cadctl
_ROUTER_HOME = str(ROOT)

DEFAULT_DWG = os.path.join(_ROUTER_HOME, "tests", "fixtures", "native_sample.dwg")
DEFAULT_COMPARE_PATH = r"D:\80_archive\dev-retirement-20261012\alm-build\data\input0616.dwg"
DEFAULT_SEED = os.path.join(_ROUTER_HOME, "tests", "fixtures", "blank_seed.dwg")


def sha256_file(path: Optional[str]) -> Optional[str]:
    if not path or not os.path.isfile(path):
        return None
    h = hashlib.sha256()
    with open(path, "rb") as fh:
        for chunk in iter(lambda: fh.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def check_identity(path_a: str, path_b: str) -> Dict[str, Any]:
    sha_a = sha256_file(path_a)
    sha_b = sha256_file(path_b)
    return {
        "path_a": path_a, "path_b": path_b,
        "exists_a": bool(path_a and os.path.isfile(path_a)),
        "exists_b": bool(path_b and os.path.isfile(path_b)),
        "sha256_a": sha_a, "sha256_b": sha_b,
        "identical": bool(sha_a) and bool(sha_b) and sha_a == sha_b,
    }


CERTIFIED_BUCKETS: Dict[Tuple[str, str], str] = {
    ("LINE", "line"): "line",
    ("CIRCLE", "circle"): "circle",
    ("ARC", "arc"): "arc",
    ("ELLIPSE", "ellipse"): "ellipse",
    ("SPLINE", "spline"): "spline",
    ("LWPOLYLINE", "lwpolyline"): "lwpolyline",
    ("POLYLINE", "polyline"): "polyline2d_or_polyline3d",
    ("POLYLINE", "polygon_mesh"): "polygonmesh",
    ("POLYLINE", "poly_face_mesh"): "polyfacemesh",
    ("TEXT", "text"): "text",
    ("MTEXT", "mtext"): "mtext",
    ("MLINE", "mline"): "mline",
    ("LEADER", "leader"): "leader",
    ("MULTILEADER", "leader"): "mleader",
    ("DIMENSION", "dimension"): "dimension_all_subtypes",
    ("INSERT", "block_reference"): "insert",
}

CERTIFIED_KINDS: Set[str] = {kind for (_dxf, kind) in CERTIFIED_BUCKETS}
DIFF_SCOPE = "full_database"

_OUT_OF_CLASS_REASON_BY_DXF: Dict[str, str] = {
    "HATCH": "attended_or_read_pending (a1-hatchread wave in progress)",
    "ATTDEF": "in_progress (p3-insattr wave: block def_entities ATTDEF)",
    "ATTRIB": "in_progress (p3-insattr wave: INSERT-attached ATTRIB)",
    "VIEWPORT": "no_wave_assignment_as_of_ced3ee8",
    "POINT": "no_wave_assignment_as_of_ced3ee8",
    "SOLID": "no_wave_assignment_as_of_ced3ee8",
}


def classify_entity_bucket(dxf_name: str, kind: str) -> str:
    label = CERTIFIED_BUCKETS.get((dxf_name, kind))
    if label is not None:
        return label
    if kind in copies.KINDS:
        return "copied_from_source"
    if kind == "unsupported":
        return "unmapped_native_class"
    return _OUT_OF_CLASS_REASON_BY_DXF.get(dxf_name, "recognized_not_certified")


def census_report(ir: Dict[str, Any]) -> Dict[str, Any]:
    entities = [e for e in (ir.get("entities") or []) if isinstance(e, dict)]
    by_bucket: Counter = Counter()
    for e in entities:
        dxf = e.get("dxf_name", "") or ""
        kind = (e.get("geometry") or {}).get("kind", "") or ""
        by_bucket[(dxf, kind)] += 1

    rows = []
    certified_total = 0
    out_of_class_total = 0
    for (dxf, kind), count in sorted(by_bucket.items(), key=lambda kv: (-kv[1], kv[0])):
        is_certified = (dxf, kind) in CERTIFIED_BUCKETS
        rows.append({
            "dxf_name": dxf, "kind": kind, "count": count,
            "certified": is_certified,
            "label": classify_entity_bucket(dxf, kind),
        })
        if is_certified:
            certified_total += count
        else:
            out_of_class_total += count

    block_defs = ir.get("block_definitions") or []
    block_def_entity_total = 0
    block_def_by_bucket: Counter = Counter()
    for bd in block_defs:
        if not isinstance(bd, dict):
            continue
        bd_entities = bd.get("entities")
        if bd_entities is None:
            bd_entities = bd.get("def_entities") or []
        for e in bd_entities:
            if not isinstance(e, dict):
                continue
            block_def_entity_total += 1
            dxf = e.get("dxf_name", "") or ""
            kind = (e.get("geometry") or {}).get("kind", "") or ""
            block_def_by_bucket[(dxf, kind)] += 1

    symbol_tables = ir.get("symbol_tables") or {}
    symbol_table_counts = {
        k: (len(v) if isinstance(v, list) else None) for k, v in symbol_tables.items()
    }

    return {
        "modelspace_entity_total": len(entities),
        "certified_total": certified_total,
        "out_of_class_total": out_of_class_total,
        "by_bucket": rows,
        "block_definitions_count": len(block_defs),
        "block_definitions_entity_total": block_def_entity_total,
        "block_definitions_by_bucket": [
            {"dxf_name": d, "kind": k, "count": c}
            for (d, k), c in sorted(block_def_by_bucket.items(), key=lambda kv: (-kv[1], kv[0]))
        ],
        "symbol_tables_present": sorted(symbol_tables.keys()),
        "symbol_table_record_counts": symbol_table_counts,
        "diagnostics_entities_by_type": (ir.get("diagnostics") or {}).get("entities_by_type"),
    }


def filter_ir_to_certified(ir: Dict[str, Any], *, kinds: Optional[Set[str]] = None,
                           limit: Optional[int] = None,
                           per_kind_limit: Optional[int] = None) -> Dict[str, Any]:
    known_kinds = CERTIFIED_KINDS | copies.KINDS | {"unsupported"}
    allowed_kinds = known_kinds if kinds is None else (known_kinds & set(kinds))
    out_entities: List[Dict[str, Any]] = []
    per_kind_seen: Dict[str, int] = defaultdict(int)
    for e in (ir.get("entities") or []):
        if not isinstance(e, dict):
            continue
        dxf = e.get("dxf_name", "") or ""
        kind = (e.get("geometry") or {}).get("kind", "") or ""
        if not copies.is_copied(e) and (dxf, kind) not in CERTIFIED_BUCKETS or kind not in allowed_kinds:
            continue
        if per_kind_limit is not None and per_kind_seen[kind] >= per_kind_limit:
            continue
        out_entities.append(e)
        per_kind_seen[kind] += 1
        if limit is not None and len(out_entities) >= limit:
            break
    filtered = dict(ir)
    filtered["entities"] = out_entities
    return filtered


def apply_def_entity_budget(ir: Dict[str, Any],
                            max_def_entities: int) -> Tuple[Dict[str, Any], List[Dict[str, Any]]]:
    dropped: List[Dict[str, Any]] = []
    kept: List[Dict[str, Any]] = []
    for bd in (ir.get("block_definitions") or []):
        n = len(bd.get("def_entities") or [])
        if n > max_def_entities:
            dropped.append({
                "name": bd.get("name"), "handle": bd.get("handle"),
                "def_entity_count": n,
                "reason": "def_entity_count %d > --max-def-entities-per-block %d" % (
                    n, max_def_entities),
            })
        else:
            kept.append(bd)
    out = dict(ir)
    out["block_definitions"] = kept
    return out, dropped


_DIMSTYLE_FIELDS_FALLBACK = ("dimtxt", "dimasz", "dimexe", "dimexo", "dimdec",
                            "dimscale", "dimclrd", "dimclre", "dimclrt", "dimse1")


def layer_op_args_from_record(record: Dict[str, Any], op_roundtrip_probe_mod) -> Dict[str, Any]:
    args: Dict[str, Any] = {"name": record.get("name")}
    for k in op_roundtrip_probe_mod.LAYER_RECORD_FIELDS:
        if k in record:
            args[k] = record[k]
    return args


def dimstyle_op_args_from_record(record: Dict[str, Any], op_roundtrip_probe_mod) -> Dict[str, Any]:
    fields = getattr(op_roundtrip_probe_mod, "DIMSTYLE_RECORD_FIELDS", _DIMSTYLE_FIELDS_FALLBACK)
    args: Dict[str, Any] = {"name": record.get("name")}
    for k in fields:
        if k in record:
            args[k] = record[k]
    return args


def record_diff_report(label: str, records: List[Dict[str, Any]], actual_ir: Dict[str, Any], *,
                       table_key: str, fields: Tuple[str, ...],
                       diff_fn: Callable[[Dict[str, Any], Optional[Dict[str, Any]]], List[str]]
                       ) -> Dict[str, Any]:
    actual_by_name = {
        r.get("name"): r for r in ((actual_ir.get("symbol_tables") or {}).get(table_key) or [])
        if isinstance(r, dict)
    }
    rows = []
    zero_diff_count = 0
    for rec in records:
        name = rec.get("name")
        expected = {k: rec[k] for k in fields if k in rec}
        actual = actual_by_name.get(name)
        diff = diff_fn(expected, actual)
        if not diff:
            zero_diff_count += 1
        rows.append({"name": name, "expected": expected, "actual": actual, "record_diff": diff})
    return {
        "label": label, "table_key": table_key,
        "record_count": len(records), "zero_diff_count": zero_diff_count,
        "rows": rows,
    }


def per_kind_verdict(pre_ir: Dict[str, Any], diff: Dict[str, Any], *,
                     deferred: Optional[List[Dict[str, Any]]] = None) -> Dict[str, Any]:
    pre_counts: Counter = Counter(
        e.get("dxf_name", "") or "" for e in (pre_ir.get("entities") or []) if isinstance(e, dict))
    by_type = (diff.get("summary") or {}).get("by_type") or {}
    changed = diff.get("changed_handles") or []
    dxf_names_by_kind: Dict[str, Set[str]] = defaultdict(set)
    for dxf_name, kind in CERTIFIED_BUCKETS:
        dxf_names_by_kind[kind].add(dxf_name)
    dxf_by_deferred_kind = {
        kind: next(iter(dxf_names))
        for kind, dxf_names in dxf_names_by_kind.items()
        if len(dxf_names) == 1
    }
    deferred_counts: Counter = Counter()
    for rec in deferred or []:
        if not isinstance(rec, dict):
            continue
        dxf_name = dxf_by_deferred_kind.get(rec.get("kind", "") or "")
        if dxf_name:
            deferred_counts[dxf_name] += 1

    examples: Dict[str, Dict[str, List[Dict[str, Any]]]] = defaultdict(lambda: defaultdict(list))
    for rec in changed:
        dxf = rec.get("dxf_name", "") or ""
        bucket = examples[dxf][rec.get("change", "")]
        if len(bucket) < 3:
            bucket.append(rec)

    rows = []
    for dxf in sorted(set(pre_counts) | set(by_type)):
        pre_count = pre_counts.get(dxf, 0)
        t = by_type.get(dxf, {})
        added, removed, modified = t.get("added", 0), t.get("removed", 0), t.get("modified", 0)
        deferred_count = deferred_counts.get(dxf, 0)
        rows.append({
            "dxf_name": dxf,
            "regen_attempted_count": pre_count,
            "deferred_count": deferred_count,
            "attempted_live_count": max(pre_count - deferred_count, 0),
            "diff0_count": pre_count - modified - removed,
            "modified_count": modified,
            "removed_count": removed,
            "added_count": added,
            "examples": {ch: examples[dxf][ch] for ch in ("removed", "modified", "added")
                        if examples[dxf].get(ch)},
        })
    totals = {
        k: sum(r[k] for r in rows)
        for k in ("regen_attempted_count", "diff0_count", "modified_count", "removed_count", "added_count")
    }
    totals["deferred_count"] = sum(r["deferred_count"] for r in rows)
    totals["attempted_live_count"] = sum(r["attempted_live_count"] for r in rows)
    return {
        "comparison_basis": (diff.get("diagnostics") or {}).get("comparison_basis"),
        "rows": rows,
        "totals": totals,
    }


def record_op_args_from_record(record: Dict[str, Any], fields: Tuple[str, ...]) -> Dict[str, Any]:
    args: Dict[str, Any] = {"name": record.get("name")}
    for k in fields:
        if k in record:
            args[k] = record[k]
    return args


RECORD_TABLE_CLASSES: Tuple[Dict[str, str], ...] = (
    {"label": "layer", "op_name": "create_layer", "table_key": "layers",
     "fields_attr": "LAYER_RECORD_FIELDS", "diff_attr": "layer_record_diff"},
    {"label": "dimstyle", "op_name": "create_dimstyle", "table_key": "dim_styles",
     "fields_attr": "DIMSTYLE_RECORD_FIELDS", "diff_attr": "dimstyle_record_diff"},
    {"label": "linetype", "op_name": "create_linetype", "table_key": "linetypes",
     "fields_attr": "LINETYPE_RECORD_FIELDS", "diff_attr": "linetype_record_diff"},
    {"label": "textstyle", "op_name": "create_textstyle", "table_key": "text_styles",
     "fields_attr": "TEXTSTYLE_RECORD_FIELDS", "diff_attr": "textstyle_record_diff"},
    {"label": "ucs", "op_name": "create_ucs", "table_key": "ucs",
     "fields_attr": "UCS_RECORD_FIELDS", "diff_attr": "ucs_record_diff"},
    {"label": "view", "op_name": "create_view", "table_key": "views",
     "fields_attr": "VIEW_RECORD_FIELDS", "diff_attr": "view_record_diff"},
    {"label": "vport", "op_name": "create_vport", "table_key": "viewports",
     "fields_attr": "VPORT_RECORD_FIELDS", "diff_attr": "vport_record_diff"},
)


EXCLUDED_TABLE_KINDS: Dict[str, str] = {
    "app_id": (
        "app_id replay is not wired into build_records_patch: there is no "
        "RECORD_SPECS entry or adapter that emits write.regapp.register from "
        "symbol_tables.app_ids. The native M08C operation can persist a RegApp "
        "in the staged working database, but counting app_ids as applied before "
        "the replay mapping exists would be FM8. Deferred until that mapping is "
        "wired and verified."
    ),
}


_RESERVED_RECORD_NAMES: Dict[str, frozenset] = {
    "layer": frozenset({"0"}),
    "linetype": frozenset({"ByLayer", "ByBlock", "Continuous"}),
    "textstyle": frozenset({"Standard"}),
    "dimstyle": frozenset({"Standard"}),
    "vport": frozenset({"*Active"}),
}


def _is_reserved_record(label: str, name: Any) -> bool:
    if not isinstance(name, str) or not name:
        return False
    if name.startswith("*"):
        return True
    return name in _RESERVED_RECORD_NAMES.get(label, frozenset())


def referenced_record_names(census_ir: Dict[str, Any],
                            table_classes: Tuple[Dict[str, str], ...] = RECORD_TABLE_CLASSES
                            ) -> Dict[str, set]:
    st = census_ir.get("symbol_tables") or {}
    label_by_key = {cls["table_key"]: cls["label"] for cls in table_classes}
    used: Dict[str, set] = {cls["label"]: set() for cls in table_classes}

    def _mark(table_key: str, name: Any) -> None:
        label = label_by_key.get(table_key)
        if label is not None and isinstance(name, str) and name:
            used[label].add(name)

    def _iter_all_entities():
        for e in census_ir.get("entities") or []:
            if isinstance(e, dict):
                yield e
        for bd in census_ir.get("block_definitions") or []:
            for e in (bd.get("def_entities") or []):
                if isinstance(e, dict):
                    yield e

    for e in _iter_all_entities():
        _mark("layers", e.get("layer"))

    layers_by_name = {r.get("name"): r for r in (st.get("layers") or [])
                      if isinstance(r, dict)}
    for layer_name in list(used.get("layer", ())):
        rec = layers_by_name.get(layer_name)
        if isinstance(rec, dict):
            _mark("linetypes", rec.get("linetype"))

    dimstyles_by_name = {r.get("name"): r for r in (st.get("dim_styles") or [])
                         if isinstance(r, dict)}
    for ds_name in list(used.get("dimstyle", ())):
        rec = dimstyles_by_name.get(ds_name)
        if isinstance(rec, dict):
            _mark("text_styles", rec.get("dimtxsty"))
            for f in ("dimltype", "dimltex1", "dimltex2"):
                _mark("linetypes", rec.get(f))

    return used


VPORT_ACTIVE_RECORD_NAME = "*Active"
VPORT_MANAGED_FIELDS: Tuple[str, ...] = ("center", "height", "width")


def classify_vport_managed_drift(row: Dict[str, Any]) -> Dict[str, Any]:
    record_diff = list(row.get("record_diff") or [])
    if row.get("name") != VPORT_ACTIVE_RECORD_NAME:
        return dict(row, managed_field_drift=[])
    managed = [f for f in record_diff if f in VPORT_MANAGED_FIELDS]
    real = [f for f in record_diff if f not in VPORT_MANAGED_FIELDS]
    expected = row.get("expected") or {}
    actual = row.get("actual") or {}
    drift = [{"field": f, "expected": expected.get(f), "actual": (actual or {}).get(f)}
             for f in managed]
    return dict(row, record_diff=real, managed_field_drift=drift)


def build_records_patch(census_ir: Dict[str, Any], target_dwg: Dict[str, Any], patch_id: str, *,
                        op_roundtrip_probe_mod=None, table_classes: Tuple[Dict[str, str], ...] = RECORD_TABLE_CLASSES,
                        per_table_limit: Optional[int] = None, include_unreferenced: bool = True
                        ) -> Tuple[Dict[str, Any], Dict[str, Any]]:
    op_roundtrip_probe_mod = op_roundtrip_probe_mod or importlib.import_module("op_roundtrip_probe")
    operations: List[Dict[str, Any]] = []
    postconditions: List[Dict[str, Any]] = []
    skipped_unnamed: Dict[str, int] = {}
    skipped_unreferenced: Dict[str, int] = {}
    per_table_requested: Dict[str, int] = {}
    referenced = (referenced_record_names(census_ir, table_classes)
                  if not include_unreferenced else None)
    for cls in table_classes:
        records = [r for r in ((census_ir.get("symbol_tables") or {}).get(cls["table_key"]) or [])
                  if isinstance(r, dict)]
        fields = getattr(op_roundtrip_probe_mod, cls["fields_attr"], ())
        count = 0
        for rec in records:
            if per_table_limit is not None and count >= per_table_limit:
                break
            if not rec.get("name"):
                skipped_unnamed[cls["label"]] = skipped_unnamed.get(cls["label"], 0) + 1
                continue
            name = rec.get("name")
            if (not include_unreferenced
                    and not _is_reserved_record(cls["label"], name)
                    and name not in referenced.get(cls["label"], frozenset())):
                skipped_unreferenced[cls["label"]] = skipped_unreferenced.get(cls["label"], 0) + 1
                continue
            args = record_op_args_from_record(rec, fields)
            operations.append({"step_id": "%s_%d" % (cls["label"], count),
                              "operation": cls["op_name"], "args": args})
            postconditions.append({"subject": "%s_exists" % cls["label"], "op": "exists", "value": args["name"]})
            count += 1
        per_table_requested[cls["label"]] = count
    patch = {
        "schema": "autocad_mcp.cad_patch.v1",
        "patch_id": patch_id,
        "title": "table-record regen from census IR (%d ops)" % len(operations),
        "source_agent": "full_roundtrip_capstone",
        "target_dwg": target_dwg,
        "operations": operations,
        "postconditions": postconditions,
        "policy": {"staged_copy": True, "write_mode": "write_copy"},
    }
    return patch, {
        "skipped_unnamed": skipped_unnamed,
        "skipped_unreferenced": skipped_unreferenced,
        "per_table_requested": per_table_requested,
        "include_unreferenced": include_unreferenced,
        "excluded_table_kinds": dict(EXCLUDED_TABLE_KINDS),
    }


def table_record_diff_reports(census_ir: Dict[str, Any], post_ir: Optional[Dict[str, Any]], *,
                              op_roundtrip_probe_mod=None,
                              table_classes: Tuple[Dict[str, str], ...] = RECORD_TABLE_CLASSES,
                              per_table_limit: Optional[int] = None,
                              unavailable_reason: Optional[str] = None) -> Dict[str, Any]:
    op_roundtrip_probe_mod = op_roundtrip_probe_mod or importlib.import_module("op_roundtrip_probe")
    reports: Dict[str, Any] = {}
    for cls in table_classes:
        records = [r for r in ((census_ir.get("symbol_tables") or {}).get(cls["table_key"]) or [])
                  if isinstance(r, dict) and r.get("name")]
        if per_table_limit is not None:
            records = records[:per_table_limit]
        if post_ir is None:
            reports[cls["label"]] = {
                "label": cls["label"], "table_key": cls["table_key"],
                "records_compared": 0, "zero_diff_count": 0, "rows": [], "diffs": [],
                "structural_note": (unavailable_reason or
                    "post-regen IR unavailable -- the records regen batch did not reach "
                    "post-inspect, so no post-regen record-diff could be computed for this "
                    "table (this is NOT a zero-diff pass; see records_regen.apply_status)"),
            }
            continue
        fields = getattr(op_roundtrip_probe_mod, cls["fields_attr"], ())
        diff_fn = (getattr(op_roundtrip_probe_mod, cls["diff_attr"], None)
                  or getattr(op_roundtrip_probe_mod, "layer_record_diff", None))
        base = record_diff_report(cls["label"], records, post_ir, table_key=cls["table_key"],
                                  fields=fields, diff_fn=diff_fn)
        rows = base["rows"]
        if cls["label"] == "vport":
            rows = [classify_vport_managed_drift(row) for row in rows]
        zero_diff_count = sum(1 for row in rows if not row["record_diff"])
        reports[cls["label"]] = {
            "label": base["label"], "table_key": base["table_key"],
            "records_compared": base["record_count"], "zero_diff_count": zero_diff_count,
            "rows": rows,
            "diffs": [row for row in rows if row["record_diff"]],
            "structural_note": (None if records else
                "0 named records in census for this table -- vacuously 0 compared, "
                "not evidence of a passing roundtrip"),
        }
    return reports


def regen_gate_report(op_count: int, apply_result: Optional[Dict[str, Any]]) -> Dict[str, Any]:
    apply_result = apply_result or {}
    applied_ops = apply_result.get("applied_ops")
    op_count_applied = apply_result.get("op_count_applied")
    if op_count_applied is not None:
        applied_count = op_count_applied
    elif isinstance(applied_ops, list):
        applied_count = len(applied_ops)
    else:
        applied_count = 0

    deferred_ops = [d for d in (apply_result.get("deferred_ops") or []) if isinstance(d, dict)]
    dropped_ops: List[Dict[str, Any]] = [
        {"index": d.get("index"), "operation": d.get("operation"), "reason": d.get("reason")}
        for d in deferred_ops
    ]
    unexplained = op_count - (applied_count + len(dropped_ops))
    if unexplained > 0:
        dropped_ops.append({
            "index": None, "operation": None,
            "reason": ("%d op(s) unaccounted for by applied_count + deferred_ops "
                      "(apply_result status=%r, reason=%r)"
                      % (unexplained, apply_result.get("status"), apply_result.get("reason"))),
        })

    apply_status = apply_result.get("status")
    has_drops = bool(dropped_ops)
    conditions = (apply_result.get("conditions") or {}).get("postconditions") or []
    only_drops = (apply_status == "partial" and bool(deferred_ops) and unexplained <= 0
                  and all(c.get("status") == "pass" for c in conditions))
    if apply_status == "ok" or only_drops:
        gate_status = "ok_with_drops" if has_drops else "ok"
    else:
        gate_status = apply_status or "unknown"

    return {
        "requested_count": op_count,
        "applied_count": applied_count,
        "dropped_count": len(dropped_ops),
        "dropped_ops": dropped_ops,
        "apply_status": apply_status,
        "gate_status": gate_status,
        "ok": gate_status == "ok",
    }


_GATE_OK_STATUSES = ("ok", "ok_with_drops")


def combine_gate_statuses(statuses: List[str]) -> str:
    if not statuses:
        return "ok"
    if all(s in _GATE_OK_STATUSES for s in statuses):
        return "ok_with_drops" if any(s == "ok_with_drops" for s in statuses) else "ok"
    for s in statuses:
        if s not in _GATE_OK_STATUSES:
            return s
    return "ok_with_drops"


def resolvable_ops_report(patch: Dict[str, Any], patch_ops_mod=None) -> Dict[str, Any]:
    patch_ops_mod = patch_ops_mod or importlib.import_module("patch_ops")
    live_map = patch_ops_mod.NATIVE_WRITE_OP_MAP
    resolvable, unresolvable = [], []
    for op in patch.get("operations") or []:
        (resolvable if op.get("operation") in live_map else unresolvable).append(op)
    return {
        "resolvable_count": len(resolvable),
        "unresolvable_count": len(unresolvable),
        "unresolvable_op_ids": sorted({op.get("operation") for op in unresolvable}),
    }


def run_census(dwg_path: str, run_dir: str) -> Dict[str, Any]:
    answer = cadctl.Cad().inspect(dwg_path, run_dir, mode="rich", include_rich=True)
    return {"ok": answer.get("status") == "ok", "ir_path": answer.get("dwg_graph_ir"),
            "entity_count": answer.get("entity_count"), "reason": answer.get("reason")}


def census_extraction_vacuous(census_ir: Dict[str, Any]) -> bool:
    return (not (census_ir.get("entities") or [])
            and not (census_ir.get("block_definitions") or []))


def run_census_with_vacuous_retry(dwg_path: str, out_dir: str,
                                  *, retries: int = 2, pause_seconds: float = 10.0,
                                  allow_empty: bool = False, census_fn=None):
    census_fn = census_fn or run_census
    attempts = 0
    census: Dict[str, Any] = {}
    census_ir = None
    while attempts <= retries:
        attempts += 1
        census_dir = os.path.join(
            out_dir, "census" if attempts == 1 else "census_retry%d" % (attempts - 1))
        census = census_fn(dwg_path, census_dir)
        if not census.get("ok"):
            return census, None, attempts, False
        census_ir = json.load(open(census["ir_path"], encoding="utf-8-sig"))
        if allow_empty or not census_extraction_vacuous(census_ir):
            return census, census_ir, attempts, False
        if attempts <= retries:
            time.sleep(pause_seconds)
    return census, census_ir, attempts, True


def run_records_batch(census_ir: Dict[str, Any], blank_seed_path: str, run_dir: str,
                      patch_id: str, *, per_table_limit: Optional[int] = None,
                      table_classes: Tuple[Dict[str, str], ...] = RECORD_TABLE_CLASSES,
                      include_unreferenced: bool = True,
                      op_roundtrip_probe_mod=None, patch_engine_mod=None) -> Dict[str, Any]:
    op_roundtrip_probe_mod = op_roundtrip_probe_mod or importlib.import_module("op_roundtrip_probe")
    patch_engine_mod = patch_engine_mod or importlib.import_module("patch_engine")
    target_dwg = {
        "original_path": os.path.abspath(blank_seed_path),
        "staged_path": os.path.join(run_dir, "staged_input.dwg"),
    }
    patch, build_meta = build_records_patch(
        census_ir, target_dwg, patch_id, op_roundtrip_probe_mod=op_roundtrip_probe_mod,
        table_classes=table_classes, per_table_limit=per_table_limit,
        include_unreferenced=include_unreferenced)
    ops_report = resolvable_ops_report(patch)
    t0 = time.time()
    result = patch_engine_mod.apply_staged(patch, blank_seed_path, run_dir)
    elapsed = time.time() - t0
    op_count = len(patch.get("operations") or [])
    return {
        "patch": patch, "build_meta": build_meta, "resolvable_ops": ops_report,
        "apply_result": result, "op_count": op_count, "elapsed_seconds": elapsed,
        "seconds_per_op": (elapsed / op_count) if op_count else None,
    }


def run_regen_batch(filtered_ir: Dict[str, Any], blank_seed_path: str, run_dir: str,
                    patch_id: str, *, batch_size: Optional[int] = None,
                    ir_to_patch_mod=None, patch_engine_mod=None
                    ) -> Dict[str, Any]:
    ir_to_patch_mod = ir_to_patch_mod or importlib.import_module("ir_to_patch")
    patch_engine_mod = patch_engine_mod or importlib.import_module("patch_engine")
    target_dwg = {
        "original_path": os.path.abspath(blank_seed_path),
        "staged_path": os.path.join(run_dir, "staged_input.dwg"),
    }
    patch, deferred = ir_to_patch_mod.build_patch_from_ir(filtered_ir, target_dwg, patch_id)
    ops_report = resolvable_ops_report(patch)
    t0 = time.time()
    if batch_size is None:
        result = patch_engine_mod.apply_staged(patch, blank_seed_path, run_dir)
    else:
        result = patch_engine_mod.apply_staged(
            patch, blank_seed_path, run_dir,
            batch_options={"enabled": True, "max_ops_per_batch": batch_size,
                           "pre_inspect": "full", "post_inspect": "full"})
    elapsed = time.time() - t0
    op_count = len(patch.get("operations") or [])
    return {
        "patch": patch, "deferred": deferred, "resolvable_ops": ops_report,
        "apply_result": result, "op_count": op_count, "elapsed_seconds": elapsed,
        "seconds_per_op": (elapsed / op_count) if op_count else None,
    }


def build_regen_summary(batch: Dict[str, Any], gate: Dict[str, Any]) -> Dict[str, Any]:
    apply_result = (batch or {}).get("apply_result") or {}
    batch_env = apply_result.get("batch") or {}
    plan = batch_env.get("plan") or {}
    return {
        "op_count": batch["op_count"], "deferred_count": len(batch["deferred"]),
        "resolvable_ops": batch["resolvable_ops"],
        "elapsed_seconds": batch["elapsed_seconds"], "seconds_per_op": batch["seconds_per_op"],
        "apply_status": apply_result.get("status"),
        "apply_reason": apply_result.get("reason"),
        "batch_size": plan.get("max_ops_per_batch"),
        "batch_count": (plan.get("totals") or {}).get("batch_count"),
        "gate": gate,
    }


def pre_ir_path(run_dir: str) -> str:
    return os.path.join(run_dir, "pre", "dwg_graph_ir.json")


def post_ir_path(run_dir: str) -> str:
    return os.path.join(run_dir, "post", "dwg_graph_ir.json")


def isolate_regenerated_entities(pre_ir: Dict[str, Any], post_ir: Dict[str, Any], *,
                                 op_roundtrip_probe_mod=None, cad_diff_mod=None) -> Dict[str, Any]:
    op_roundtrip_probe_mod = op_roundtrip_probe_mod or importlib.import_module("op_roundtrip_probe")
    return op_roundtrip_probe_mod.added_entities_ir(pre_ir, post_ir, cad_diff_mod=cad_diff_mod)


def ensure_blank_seed(seed_path: str, run_dir: str, *, mint_blank_seed_mod=None) -> Dict[str, Any]:
    if os.path.isfile(seed_path):
        return {"minted": False, "seed_path": seed_path, "reason": "already present"}
    mint_blank_seed_mod = mint_blank_seed_mod or importlib.import_module("mint_blank_seed")
    mint_run_dir = os.path.join(run_dir, "mint_blank_seed")
    result = mint_blank_seed_mod.mint_blank_seed(
        template=None, output=__import__("pathlib").Path(seed_path),
        run_dir=__import__("pathlib").Path(mint_run_dir))
    return {"minted": True, "seed_path": seed_path, "mint_result": result}


def resolve_regen_target(seed_path: Optional[str], fallback_dwg: str) -> Dict[str, Any]:
    if seed_path and os.path.isfile(seed_path):
        return {"target": seed_path, "used_blank_seed": True}
    return {"target": fallback_dwg, "used_blank_seed": False,
           "reason": "no blank seed on disk; regenerating onto the source drawing's own "
                    "staged copy and isolating new handles instead (isolate_regenerated_entities)"}


def _write_json(path: str, obj: Any) -> str:
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "w", encoding="utf-8") as fh:
        json.dump(obj, fh, ensure_ascii=False, indent=2, default=str)
    return path


def build_arg_parser() -> argparse.ArgumentParser:
    ap = argparse.ArgumentParser(
        description="full_roundtrip_capstone: full-drawing extract -> regen "
                    "(certified classes) -> re-extract -> handle-independent "
                    "multiset diff, on the real lane-A production drawing.")
    ap.add_argument("--dwg", default=DEFAULT_DWG, help="source DWG (read-only; staged internally)")
    ap.add_argument("--compare-path", default=DEFAULT_COMPARE_PATH,
                   help="workitem production file to identity-check --dwg against")
    ap.add_argument("--skip-identity", action="store_true")
    ap.add_argument("--seed", default=DEFAULT_SEED,
                   help="blank-seed target DWG if present on disk (OPTIONAL -- falls back to "
                        "regenerating onto --dwg's own staged copy + isolating new handles "
                        "when absent; see resolve_regen_target/isolate_regenerated_entities)")
    ap.add_argument("--mint-seed-if-missing", action="store_true",
                   help="attempt lab/mint_blank_seed.py if --seed is absent, instead of "
                        "falling back to --dwg as the regen target")
    ap.add_argument("--out-dir", required=True, help="run output directory")
    ap.add_argument("--census-only", action="store_true", help="stop after the census; no regen/diff")
    ap.add_argument("--kinds", default=None, help="comma-separated geometry.kind allowlist for regen")
    ap.add_argument("--limit", type=int, default=None, help="global op cap for this batch")
    ap.add_argument("--per-kind-limit", type=int, default=None, help="per-kind op cap for this batch")
    ap.add_argument("--batch-size", type=int, default=None,
                   help="max ops per accoreconsole write batch; routes the regen "
                        "apply_staged call to the canonical batched lane "
                        "(batch_options, #40/#47) with full pre/post inspects")
    ap.add_argument("--max-def-entities-per-block", type=int, default=None,
                   help="drop block_definitions entries with more def_entities than this "
                        "from the regen input; their INSERTs then defer honestly in "
                        "ir_to_patch ('no block_definitions entry'). Whole-def drop with "
                        "an explicit report -- never a silent truncation")
    ap.add_argument("--with-records", action="store_true",
                   help="also regen+record-diff layer/dimstyle tables (stretch)")
    ap.add_argument("--cross-verify", dest="cross_verify", action=argparse.BooleanOptionalAction, default=True,
                   help="run LibreDWG sidecar verification as a post-write gate (default: on)")
    ap.add_argument("--visual-gate", dest="visual_gate", action=argparse.BooleanOptionalAction, default=True,
                   help="run SVG->raster SSIM visual verification as a post-write gate (default: on)")
    ap.add_argument("--interior-gate", dest="interior_gate", action=argparse.BooleanOptionalAction, default=True,
                   help="gate on block-interior fidelity (blockdef_diff census vs post, "
                        "anon_remap-aware): fraction must not regress below the committed "
                        "ratchet baseline (default: on; P8, approved 2026-07-09)")
    ap.add_argument("--semantic-gates", dest="semantic_gates", action=argparse.BooleanOptionalAction, default=True,
                   help="run semantic-gates (L5 dimension-geometry consistency): on by default")
    ap.add_argument("--interior-baseline", type=float, default=None,
                   help="override the interior-gate ratchet floor (default: read "
                        "lab/config/roundtrip_interior_baseline.json)")
    ap.add_argument("--allow-empty-census", action="store_true",
                   help="accept a 0-entity/0-blockdef extraction as census truth. Without "
                        "this flag a vacuous extraction is retried and then FAILS the run "
                        "(fail-closed guard for the accoreconsole blank-document race)")
    return ap


def interior_gate_report(census_ir, post_ir, *, anon_remap=None,
                         baseline=None, baseline_source=None):
    blockdef_diff_mod = importlib.import_module("blockdef_diff")
    interior = blockdef_diff_mod.diff_block_definitions(
        census_ir, post_ir, name_map=anon_remap)
    totals = interior.get("totals") or {}
    fraction = totals.get("interior_diff0_fraction")
    gate = {
        "schema": "autocad_mcp.interior_gate.v1",
        "fraction": fraction,
        "baseline": baseline,
        "baseline_source": baseline_source,
        "diff0_total": totals.get("diff0_total"),
        "a_entity_total": totals.get("a_entity_total"),
    }
    if not totals.get("a_entity_total"):
        gate["status"] = "ok"
        gate["note"] = "no block interiors in source (vacuously ok)"
    elif baseline is None:
        gate["status"] = "blocked"
        gate["reason"] = ("no ratchet baseline (lab/config/roundtrip_interior_baseline.json "
                          "missing and no --interior-baseline)")
    elif fraction is not None and fraction + 1e-9 >= baseline:
        gate["status"] = "ok"
    else:
        gate["status"] = "blocked"
        gate["reason"] = ("interior fraction %.4f regressed below ratchet baseline %.4f"
                          % (fraction or 0.0, baseline))
    return interior, gate


def dim_semantic_gate_report(census_ir, post_ir):
    dim_geometry_mod = importlib.import_module("semantic_gates.dim_geometry")
    rows_a = dim_geometry_mod.extract_dim_relations(census_ir)
    rows_b = dim_geometry_mod.extract_dim_relations(post_ir)
    report = dim_geometry_mod.compare_dim_relations(rows_a, rows_b)
    if not rows_a:
        report["status"] = "ok"
        report["note"] = "no source dimensions (vacuously ok)"
    return report


def _load_interior_baseline():
    path = os.path.join(LAB, "config", "roundtrip_interior_baseline.json")
    if not os.path.isfile(path):
        return None, None
    doc = json.load(open(path, encoding="utf-8-sig"))
    return doc.get("baseline_fraction"), doc.get("source")


def main(argv=None) -> int:
    args = build_arg_parser().parse_args(argv)

    out_dir = os.path.abspath(args.out_dir)
    os.makedirs(out_dir, exist_ok=True)
    summary: Dict[str, Any] = {"out_dir": out_dir}

    if not args.skip_identity:
        identity = check_identity(args.dwg, args.compare_path)
        summary["identity"] = identity
        _write_json(os.path.join(out_dir, "identity.json"), identity)

    original_sha256 = sha256_file(args.dwg)
    summary["staged"] = {"original_path": os.path.abspath(args.dwg), "original_sha256": original_sha256}
    if original_sha256 is None:
        summary["status"] = "blocked"
        summary["reason"] = "input DWG not found: %s" % args.dwg
        _write_json(os.path.join(out_dir, "summary.json"), summary)
        print(json.dumps(summary, ensure_ascii=False, indent=2, default=str))
        return 2

    census, census_ir, census_attempts, census_vacuous = run_census_with_vacuous_retry(
        args.dwg, out_dir,
        allow_empty=args.allow_empty_census)
    summary["census_ok"] = bool(census.get("ok")) and not census_vacuous
    summary["census_attempts"] = census_attempts
    if not census.get("ok") or census_vacuous:
        summary["status"] = "blocked" if census_vacuous else "partial"
        summary["reason"] = (
            ("census extraction vacuous after %d attempt(s): 0 entities and 0 "
             "block definitions (VACUOUS != PASS; pass --allow-empty-census "
             "only for a genuinely empty drawing)" % census_attempts)
            if census_vacuous else census.get("reason"))
        _write_json(os.path.join(out_dir, "summary.json"), summary)
        print(json.dumps(summary, ensure_ascii=False, indent=2, default=str))
        return 2

    report = census_report(census_ir)
    summary["census_report"] = report
    _write_json(os.path.join(out_dir, "census_report.json"), report)

    original_sha_after_census = sha256_file(args.dwg)
    summary["original_unchanged_after_census"] = (
        original_sha_after_census == (summary.get("identity") or {}).get("sha256_a")
        if not args.skip_identity else None)

    if args.census_only:
        summary["status"] = "ok"
        _write_json(os.path.join(out_dir, "summary.json"), summary)
        print(json.dumps({k: v for k, v in summary.items() if k != "census_report"},
                         ensure_ascii=False, indent=2, default=str))
        return 0

    kinds = set(args.kinds.split(",")) if args.kinds else None
    filtered = filter_ir_to_certified(census_ir, kinds=kinds, limit=args.limit,
                                      per_kind_limit=args.per_kind_limit)
    summary["filtered_entity_count"] = len(filtered.get("entities") or [])

    if args.max_def_entities_per_block is not None:
        filtered, dropped_defs = apply_def_entity_budget(
            filtered, args.max_def_entities_per_block)
        summary["def_entity_budget"] = {
            "max_def_entities_per_block": args.max_def_entities_per_block,
            "dropped_block_definitions": dropped_defs,
        }

    if args.mint_seed_if_missing and not os.path.isfile(args.seed):
        seed_status = ensure_blank_seed(args.seed, out_dir)
        summary["seed_status"] = {k: v for k, v in seed_status.items() if k != "mint_result"}
        summary["mint_result"] = seed_status.get("mint_result")
    regen_target = resolve_regen_target(args.seed, args.dwg)
    summary["regen_target"] = regen_target

    regen_dir = os.path.join(out_dir, "regen")
    batch = run_regen_batch(
        filtered, regen_target["target"], regen_dir, "full_roundtrip_capstone/batch",
        batch_size=args.batch_size)
    entity_gate = regen_gate_report(batch["op_count"], batch["apply_result"])
    summary["regen"] = build_regen_summary(batch, entity_gate)
    _write_json(os.path.join(out_dir, "regen_summary.json"), summary["regen"])
    _write_json(os.path.join(out_dir, "deferred.json"), batch["deferred"])
    gate_statuses = [entity_gate["gate_status"]]

    pre_path, post_path = pre_ir_path(regen_dir), post_ir_path(regen_dir)
    records_gate = {"dropped_ops": []}
    if os.path.isfile(pre_path) and os.path.isfile(post_path):
        cad_diff_mod = importlib.import_module("cad_diff")
        pre_ir = json.load(open(pre_path, encoding="utf-8-sig"))
        post_ir = json.load(open(post_path, encoding="utf-8-sig"))
        regenerated_ir = isolate_regenerated_entities(pre_ir, post_ir, cad_diff_mod=cad_diff_mod)
        _write_json(os.path.join(out_dir, "regenerated_only_ir.json"), regenerated_ir)
        diff = cad_diff_mod.compute_diff(filtered, regenerated_ir, comparison_basis="geometry",
                                         diff_scope=DIFF_SCOPE)
        _write_json(os.path.join(out_dir, "geometry_diff.json"), diff)
        verdict = per_kind_verdict(filtered, diff, deferred=batch["deferred"])
        summary["verdict"] = verdict
        _write_json(os.path.join(out_dir, "verdict.json"), verdict)
        if args.cross_verify:
            cross_verify_mod = importlib.import_module("cross_verify")
            cross_verify_result = cross_verify_mod.cross_verify_dwg(
                os.path.join(regen_dir, "staged_output.dwg"),
                ir_path=post_path,
                out_dir=os.path.join(out_dir, "cross_verify_regen"),
            )
            summary["regen"]["cross_verify"] = cross_verify_result
            gate_statuses.append(cross_verify_result["status"])
        if args.visual_gate:
            visual_gate_mod = importlib.import_module("visual_gate")
            visual_gate_result = visual_gate_mod.visual_gate_from_ir_docs(
                filtered,
                regenerated_ir,
                diff_doc=diff,
                out_dir=os.path.join(out_dir, "visual_gate_regen"),
            )
            summary["regen"]["visual_gate"] = visual_gate_result
            gate_statuses.append(visual_gate_result["status"])
        patch_doc_path = os.path.join(regen_dir, "patch.json")
        anon_remap = None
        if os.path.isfile(patch_doc_path):
            anon_remap = (json.load(open(patch_doc_path, encoding="utf-8-sig"))
                          or {}).get("anon_remap")
        if args.interior_gate:
            baseline, baseline_source = (
                (args.interior_baseline, "--interior-baseline CLI override")
                if args.interior_baseline is not None else _load_interior_baseline())
            interior_diff, interior_gate = interior_gate_report(
                census_ir, post_ir, anon_remap=anon_remap,
                baseline=baseline, baseline_source=baseline_source)
            _write_json(os.path.join(out_dir, "interior_diff.json"), interior_diff)
            summary["regen"]["interior_gate"] = interior_gate
            gate_statuses.append(interior_gate["status"])
        if args.semantic_gates:
            dim_semantic_gate = dim_semantic_gate_report(census_ir, post_ir)
            _write_json(os.path.join(out_dir, "dim_semantic_gate.json"), dim_semantic_gate)
            summary["regen"]["dim_semantic_gate"] = dim_semantic_gate
            gate_statuses.append(dim_semantic_gate["status"])
            block_topology_mod = importlib.import_module(
                "semantic_gates.block_topology")
            topology_gate = block_topology_mod.block_topology_gate_report(
                census_ir, post_ir, name_map=anon_remap)
            _write_json(os.path.join(out_dir, "block_topology_gate.json"), topology_gate)
            summary["regen"]["block_topology_gate"] = topology_gate
            gate_statuses.append(topology_gate["status"])
    else:
        summary["verdict"] = None
        summary["verdict_skipped_reason"] = (
            "missing pre/post IR (pre=%s post=%s) -- apply_staged did not reach post-inspect"
            % (os.path.isfile(pre_path), os.path.isfile(post_path)))

    if args.with_records:
        records_dir = os.path.join(out_dir, "regen_records")
        records_batch = run_records_batch(
            census_ir, regen_target["target"], records_dir,
            "full_roundtrip_capstone/records_batch", per_table_limit=args.per_kind_limit)
        records_gate = regen_gate_report(records_batch["op_count"], records_batch["apply_result"])
        summary["records_regen"] = {
            "op_count": records_batch["op_count"],
            "skipped_unnamed": records_batch["build_meta"]["skipped_unnamed"],
            "per_table_requested": records_batch["build_meta"]["per_table_requested"],
            "resolvable_ops": records_batch["resolvable_ops"],
            "elapsed_seconds": records_batch["elapsed_seconds"],
            "seconds_per_op": records_batch["seconds_per_op"],
            "apply_status": (records_batch["apply_result"] or {}).get("status"),
            "apply_reason": (records_batch["apply_result"] or {}).get("reason"),
            "gate": records_gate,
        }
        _write_json(os.path.join(out_dir, "records_regen_summary.json"), summary["records_regen"])
        gate_statuses.append(records_gate["gate_status"])

        records_post_path = post_ir_path(records_dir)
        records_post_ir = (
            json.load(open(records_post_path, encoding="utf-8-sig"))
            if os.path.isfile(records_post_path) else None
        )
        table_diffs = table_record_diff_reports(
            census_ir, records_post_ir, per_table_limit=args.per_kind_limit,
            unavailable_reason=(
                None if records_post_ir is not None else
                "records regen batch apply_status=%r (reason=%r) -- never reached post-inspect"
                % (summary["records_regen"]["apply_status"], summary["records_regen"]["apply_reason"])
            ))
        summary["table_record_diffs"] = table_diffs
        _write_json(os.path.join(out_dir, "table_record_diffs.json"), table_diffs)
        if args.cross_verify and records_post_ir is not None:
            cross_verify_mod = importlib.import_module("cross_verify")
            cross_verify_result = cross_verify_mod.cross_verify_dwg(
                os.path.join(records_dir, "staged_output.dwg"),
                ir_path=records_post_path,
                out_dir=os.path.join(out_dir, "cross_verify_records"),
            )
            summary["records_regen"]["cross_verify"] = cross_verify_result
            gate_statuses.append(cross_verify_result["status"])
        if args.visual_gate and records_post_ir is not None:
            visual_gate_mod = importlib.import_module("visual_gate")
            visual_gate_result = visual_gate_mod.visual_gate_from_ir_paths(
                pre_ir_path(records_dir),
                records_post_path,
                diff_path=None,
                out_dir=os.path.join(out_dir, "visual_gate_records"),
            )
            summary["records_regen"]["visual_gate"] = visual_gate_result
            gate_statuses.append(visual_gate_result["status"])

    overall_gate = combine_gate_statuses(gate_statuses)
    summary["status"] = overall_gate
    summary["dropped_ops"] = (
        [dict(d, batch="entity") for d in entity_gate["dropped_ops"]] +
        ([dict(d, batch="records") for d in records_gate["dropped_ops"]] if args.with_records else [])
    )
    _write_json(os.path.join(out_dir, "summary.json"), summary)
    print(json.dumps({k: v for k, v in summary.items()
                      if k not in ("census_report",)}, ensure_ascii=False, indent=2, default=str))
    if overall_gate == "ok":
        return 0
    if overall_gate == "ok_with_drops":
        return 1
    return 2


if __name__ == "__main__":
    sys.exit(main())
