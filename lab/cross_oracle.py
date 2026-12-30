#!/usr/bin/env python3
from __future__ import annotations

import argparse
import json
import os
import shutil
import subprocess
import sys
from collections import Counter
from datetime import datetime
from typing import Any, Dict, List, Mapping, Optional, Sequence, Tuple


from places import ROOT
_ROUTER_HOME = str(ROOT)

SCHEMA_ID = "autocad_mcp.cross_oracle.v1"
IR_SCHEMA_ID = "autocad_mcp.dwg_graph_ir.v1"

_JSON_ENCODING = "utf-8-sig"

STATUS_OK = "ok"
STATUS_NOT_CERTIFIED = "not_certified"
STATUS_TRIPWIRE = "tripwire"
STATUS_DISAGREEMENT = "disagreement"
STATUS_UNAVAILABLE = "unavailable"

EXIT_OK = 0
EXIT_UNAVAILABLE = 2
EXIT_NOT_CERTIFIED = 3
EXIT_TRIPWIRE = 4
EXIT_DISAGREEMENT = 7

DEFAULT_GEOMETRY_TOLERANCE = 1e-6

_ENGINE_INTENT = {
    "accoreconsole": "dwg",
    "ezdxf": "dxf",
}


_KNOWN_ENTITY_FIELDS = frozenset({
    "handle", "stable_id", "stable_id_ordinal", "object_id", "class", "dxf_name", "owner_handle", "block_record_handle", "space",
    "layout", "layer", "linetype", "color_index", "lineweight", "visible",
    "color_method", "true_color", "xclip",
    "bbox", "geometry", "xdata", "extension_dictionary_handle", "reactors",
    "source",
})

_KNOWN_GEOMETRY_LEAF_FIELDS = frozenset({
    "kind", "start", "end", "center", "position", "base_point", "unit_dir",
    "radius", "major_axis",
    "minor_ratio", "start_angle", "end_angle", "normal", "closed", "vertices",
    "text", "height", "rotation", "block_name", "scale", "dimension_type",
    "measurement", "control_points", "degree", "loops", "pattern_name",
    "coordinates_frame", "plane_basis_owner", "legacy_polyline_type",
    "block_record_handle", "definition_to_owner_transform",
    "transform_convention", "instance_semantics",
    "p0", "p1", "p2", "p3", "edge_visibility",
    "elevation", "default_start_width", "default_end_width", "vertex_count",
    "pattern_type", "pattern_angle", "pattern_scale", "pattern_double",
    "hatch_style", "is_solid_fill", "is_associative", "is_gradient",
    "gradient_name", "gradient_type", "gradient_angle",
    "tag", "prompt", "constant", "invisible", "verifiable", "preset",
    "attributes", "leaders", "content",
    "alignment_point", "is_default_alignment", "horizontal_mode", "vertical_mode",
    "ole_type", "ole_version", "ole_user_type", "frame_corners",
    "ole_data_b64", "ole_data_sha256", "ole_data_bytes",
    "ole_data_unavailable_reason",
})

_IDENTITY_PROVENANCE_FIELDS = frozenset({
    "handle", "stable_id", "stable_id_ordinal", "object_id", "class", "dxf_name", "owner_handle", "block_record_handle", "space", "source",
})

_DEFAULT_TOP_LEVEL_COMPARE_FIELDS: Tuple[str, ...] = ("layer", "bbox")

_DEFAULT_GEOMETRY_COMPARE_FIELDS: Tuple[str, ...] = tuple(sorted(_KNOWN_GEOMETRY_LEAF_FIELDS))


def load_ir(path) -> Dict[str, Any]:
    with open(path, "r", encoding=_JSON_ENCODING) as fh:
        return json.load(fh)


def _write_json(payload: Dict[str, Any], path) -> str:
    parent = os.path.dirname(os.path.abspath(path))
    if parent and not os.path.isdir(parent):
        os.makedirs(parent, exist_ok=True)
    with open(path, "w", encoding="utf-8") as fh:
        fh.write(json.dumps(payload, ensure_ascii=False, indent=2))
        fh.write("\n")
    return str(path)


def _iter_entities(ir: Optional[Dict[str, Any]]) -> List[Dict[str, Any]]:
    entities = (ir or {}).get("entities")
    if not isinstance(entities, list):
        return []
    return [e for e in entities if isinstance(e, dict)]


def _kind_of(entity: Dict[str, Any]) -> str:
    return str(entity.get("dxf_name") or "")


def _group_by_kind(entities: Sequence[Dict[str, Any]]) -> Dict[str, List[Dict[str, Any]]]:
    grouped: Dict[str, List[Dict[str, Any]]] = {}
    for e in entities:
        grouped.setdefault(_kind_of(e), []).append(e)
    return grouped


def _resolve_field(entity: Dict[str, Any], field_path: str) -> Tuple[bool, Any]:
    cur: Any = entity
    for part in field_path.split("."):
        if not isinstance(cur, dict) or part not in cur:
            return False, None
        cur = cur[part]
    return True, cur


def _populated(entity: Dict[str, Any], field_path: str) -> Tuple[bool, Any]:
    present, value = _resolve_field(entity, field_path)
    return (present and value is not None), value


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


def _hashable(value: Any) -> Any:
    if isinstance(value, dict):
        return tuple(sorted((k, _hashable(v)) for k, v in value.items()))
    if isinstance(value, (list, tuple)):
        return tuple(_hashable(v) for v in value)
    return value


def _kind_override(kind: str, supported_fields: Optional[Mapping[str, Mapping[str, Sequence[str]]]]) -> Mapping[str, Sequence[str]]:
    cfg = supported_fields or {}
    return cfg.get(kind) or cfg.get("*") or {}


def certified_fields_for_kind(kind: str,
                              supported_fields: Optional[Mapping[str, Mapping[str, Sequence[str]]]] = None
                              ) -> List[str]:
    kind_cfg = _kind_override(kind, supported_fields)
    top = list(kind_cfg.get("top", _DEFAULT_TOP_LEVEL_COMPARE_FIELDS))
    geometry = list(kind_cfg.get("geometry", _DEFAULT_GEOMETRY_COMPARE_FIELDS))
    ordered: List[str] = []
    seen = set()
    for field in top:
        if field not in seen:
            seen.add(field)
            ordered.append(field)
    for leaf in geometry:
        field = "geometry.%s" % leaf
        if field not in seen:
            seen.add(field)
            ordered.append(field)
    return ordered


def _recognized_top_level_fields(kind: str,
                                 supported_fields: Optional[Mapping[str, Mapping[str, Sequence[str]]]]
                                 ) -> set:
    kind_cfg = _kind_override(kind, supported_fields)
    return _KNOWN_ENTITY_FIELDS | set(kind_cfg.get("top", ()))


def _recognized_geometry_leaves(kind: str,
                                supported_fields: Optional[Mapping[str, Mapping[str, Sequence[str]]]]
                                ) -> set:
    kind_cfg = _kind_override(kind, supported_fields)
    return _KNOWN_GEOMETRY_LEAF_FIELDS | set(kind_cfg.get("geometry", ()))


def _active_top_level_fields(kind: str,
                             supported_fields: Optional[Mapping[str, Mapping[str, Sequence[str]]]]
                             ) -> set:
    return {f for f in certified_fields_for_kind(kind, supported_fields) if not f.startswith("geometry.")}


def _active_geometry_leaves(kind: str,
                            supported_fields: Optional[Mapping[str, Mapping[str, Sequence[str]]]]
                            ) -> set:
    return {f.split(".", 1)[1] for f in certified_fields_for_kind(kind, supported_fields) if f.startswith("geometry.")}


def find_uncertified_oracle_fields(oracle_ir: Dict[str, Any],
                                   supported_fields: Optional[Mapping[str, Mapping[str, Sequence[str]]]] = None
                                   ) -> List[Dict[str, Any]]:
    findings: List[Dict[str, Any]] = []
    for entity in _iter_entities(oracle_ir):
        kind = _kind_of(entity)
        handle = entity.get("handle")
        allowed_top = _recognized_top_level_fields(kind, supported_fields)
        active_top = _active_top_level_fields(kind, supported_fields)
        for key in entity.keys():
            if key not in allowed_top:
                findings.append({
                    "handle": handle, "kind": kind, "field": key,
                    "reason": "field is not in the recognized dwg_graph_ir.v1 entity "
                              "schema and is not declared oracle-supported for this kind",
                })
                continue
            if key == "geometry" or key in _IDENTITY_PROVENANCE_FIELDS or key in active_top:
                continue
            present, _value = _populated(entity, key)
            if present:
                findings.append({
                    "handle": handle, "kind": kind, "field": key,
                    "reason": "field is a recognized dwg_graph_ir.v1 entity field the "
                              "oracle populated, but it is outside the ACTIVE oracle-"
                              "certified compare set for this kind (recognized != "
                              "certified -- add it to supported_fields to certify it)",
                })
        geometry = entity.get("geometry")
        if isinstance(geometry, dict):
            allowed_geom = _recognized_geometry_leaves(kind, supported_fields)
            active_geom = _active_geometry_leaves(kind, supported_fields)
            for key in geometry.keys():
                field = "geometry.%s" % key
                if key not in allowed_geom:
                    findings.append({
                        "handle": handle, "kind": kind, "field": field,
                        "reason": "geometry leaf is not in the recognized dwg_graph_ir.v1 "
                                  "geometry schema and is not declared oracle-supported "
                                  "for this kind",
                    })
                    continue
                if key in active_geom:
                    continue
                present, _value = _populated(entity, field)
                if present:
                    findings.append({
                        "handle": handle, "kind": kind, "field": field,
                        "reason": "geometry leaf is a recognized dwg_graph_ir.v1 geometry "
                                  "field the oracle populated, but it is outside the "
                                  "ACTIVE oracle-certified compare set for this kind "
                                  "(recognized != certified -- add it to supported_fields "
                                  "to certify it)",
                    })
    findings.sort(key=lambda f: (f.get("kind") or "", f.get("field") or "", f.get("handle") or ""))
    return findings


def _multiset(values: Sequence[Any], tol: float) -> Tuple[Counter, Dict[Any, Any]]:
    counts: Counter = Counter()
    representative: Dict[Any, Any] = {}
    for v in values:
        key = _hashable(_quantize(v, tol))
        counts[key] += 1
        representative.setdefault(key, v)
    return counts, representative


def compare_multiset(oracle_ir: Dict[str, Any], native_ir: Dict[str, Any],
                     supported_fields: Optional[Mapping[str, Mapping[str, Sequence[str]]]] = None,
                     geometry_tolerance: float = DEFAULT_GEOMETRY_TOLERANCE) -> Dict[str, Any]:
    oracle_entities = _iter_entities(oracle_ir)
    native_entities = _iter_entities(native_ir)
    oracle_by_kind = _group_by_kind(oracle_entities)
    native_by_kind = _group_by_kind(native_entities)

    not_certified = find_uncertified_oracle_fields(oracle_ir, supported_fields)

    kinds = sorted(set(oracle_by_kind) | set(native_by_kind))
    tripwires: List[Dict[str, Any]] = []
    disagreements: List[Dict[str, Any]] = []
    fields_checked = 0

    for kind in kinds:
        o_ents = oracle_by_kind.get(kind, [])
        n_ents = native_by_kind.get(kind, [])
        for field in certified_fields_for_kind(kind, supported_fields):
            fields_checked += 1
            o_values = [v for present, v in (_populated(e, field) for e in o_ents) if present]
            n_values = [v for present, v in (_populated(e, field) for e in n_ents) if present]
            o_count, n_count = len(o_values), len(n_values)

            if o_count > n_count:
                tripwires.append({
                    "kind": kind, "field": field,
                    "oracle_populated_count": o_count,
                    "native_populated_count": n_count,
                    "reason": "field populated in the oracle IR for %d %s entit%s but "
                              "absent/null in the native IR for at least %d of them"
                              % (o_count, kind or "(no dxf_name)",
                                 "y" if o_count == 1 else "ies", o_count - n_count),
                })
                continue

            if o_count == 0 and n_count == 0:
                continue

            o_counts, o_repr = _multiset(o_values, geometry_tolerance)
            n_counts, n_repr = _multiset(n_values, geometry_tolerance)
            if o_counts != n_counts:
                value_diffs = []
                for key in sorted(set(o_counts) | set(n_counts), key=repr):
                    oc, nc = o_counts.get(key, 0), n_counts.get(key, 0)
                    if oc != nc:
                        value_diffs.append({
                            "value": o_repr.get(key, n_repr.get(key)),
                            "oracle_count": oc, "native_count": nc,
                        })
                disagreements.append({
                    "kind": kind, "field": field,
                    "oracle_populated_count": o_count,
                    "native_populated_count": n_count,
                    "value_diffs": value_diffs,
                })

    if tripwires:
        status, exit_code = STATUS_TRIPWIRE, EXIT_TRIPWIRE
    elif disagreements:
        status, exit_code = STATUS_DISAGREEMENT, EXIT_DISAGREEMENT
    elif not_certified:
        status, exit_code = STATUS_NOT_CERTIFIED, EXIT_NOT_CERTIFIED
    else:
        status, exit_code = STATUS_OK, EXIT_OK

    warnings: List[str] = []
    if oracle_ir.get("schema") != IR_SCHEMA_ID:
        warnings.append("oracle IR schema is %r (expected %s)" % (oracle_ir.get("schema"), IR_SCHEMA_ID))
    if native_ir.get("schema") != IR_SCHEMA_ID:
        warnings.append("native IR schema is %r (expected %s)" % (native_ir.get("schema"), IR_SCHEMA_ID))

    return {
        "schema": SCHEMA_ID,
        "status": status,
        "exit_code": exit_code,
        "summary": {
            "kinds_compared": kinds,
            "fields_checked": fields_checked,
            "oracle_entity_count": len(oracle_entities),
            "native_entity_count": len(native_entities),
            "tripwire_count": len(tripwires),
            "disagreement_count": len(disagreements),
            "not_certified_count": len(not_certified),
        },
        "tripwires": tripwires,
        "disagreements": disagreements,
        "not_certified_fields": not_certified,
        "diagnostics": {
            "geometry_tolerance": geometry_tolerance,
            "warnings": warnings,
        },
    }


def _import_optional(module_name: str):
    try:
        return __import__(module_name)
    except Exception:
        return None


def _router_extract(dwg_path: str, run_dir: str, *, intent: str) -> Dict[str, Any]:
    command = [shutil.which("powershell") or "powershell", "-NoProfile", "-NonInteractive",
               "-ExecutionPolicy", "Bypass", "-File", str(ROOT / "tools" / "autocad-router.ps1"),
               "-Action", "run", "-Intent", intent, "-InputPath", os.path.abspath(dwg_path),
               "-ExtractMode", "geometry_native", "-Out", os.path.abspath(run_dir)]
    done: Dict[str, Any] = {"command": command, "exit_code": None, "envelope": None, "error": None}
    try:
        ran = subprocess.run(command, stdin=subprocess.DEVNULL, capture_output=True, text=True,
                             encoding="utf-8", errors="replace", timeout=600)
    except (OSError, subprocess.TimeoutExpired) as exc:
        done["error"] = "%s: %s" % (type(exc).__name__, exc)
        return done
    done["exit_code"] = ran.returncode
    try:
        done["envelope"] = json.loads(ran.stdout)
    except ValueError:
        done["error"] = "the router exited %s without an answer: %s" % (ran.returncode, ran.stderr.strip())
    return done


def _timestamp() -> str:
    return datetime.now().strftime("%Y%m%d_%H%M%S_%f")[:-3]


def run_live_cross_oracle(staged_dwg_path: str, native_ir: Dict[str, Any], *,
                          engine: str = "accoreconsole",
                          run_dir: Optional[str] = None,
                          router_extract=None,
                          ir_from_extract=None,
                          supported_fields: Optional[Mapping[str, Mapping[str, Sequence[str]]]] = None,
                          geometry_tolerance: float = DEFAULT_GEOMETRY_TOLERANCE) -> Dict[str, Any]:
    if engine not in _ENGINE_INTENT:
        return {
            "schema": SCHEMA_ID, "status": STATUS_UNAVAILABLE, "exit_code": EXIT_UNAVAILABLE,
            "engine": engine,
            "reason": "unknown engine %r; expected one of %s" % (engine, sorted(_ENGINE_INTENT)),
        }
    intent = _ENGINE_INTENT[engine]

    router_extract = router_extract or _router_extract

    if ir_from_extract is None:
        ir_builder_mod = _import_optional("ir_builder")
        ir_from_extract = getattr(ir_builder_mod, "build_ir_from_extract", None)
    if ir_from_extract is None:
        return {
            "schema": SCHEMA_ID, "status": STATUS_UNAVAILABLE, "exit_code": EXIT_UNAVAILABLE,
            "engine": engine, "intent": intent,
            "reason": "ir_builder.build_ir_from_extract unavailable (sibling module not importable)",
        }

    run_dir = run_dir or os.path.join(_ROUTER_HOME, "runs", "cross_oracle_%s_%s" % (engine, _timestamp()))
    run_res = router_extract(staged_dwg_path, run_dir, intent=intent)

    if run_res.get("error"):
        return {
            "schema": SCHEMA_ID, "status": STATUS_UNAVAILABLE, "exit_code": EXIT_UNAVAILABLE,
            "engine": engine, "intent": intent, "run_dir": run_dir,
            "reason": run_res["error"], "command": run_res.get("command"),
        }

    envelope = run_res.get("envelope")
    if not isinstance(envelope, dict) or envelope.get("status") != "PASS":
        return {
            "schema": SCHEMA_ID, "status": STATUS_UNAVAILABLE, "exit_code": EXIT_UNAVAILABLE,
            "engine": engine, "intent": intent, "run_dir": run_dir,
            "reason": "router did not report PASS for -Intent %s" % intent,
            "router_status": (envelope or {}).get("status"),
            "router_exit_code": run_res.get("exit_code"),
        }

    execution = envelope.get("execution") or {}
    engine_output = execution.get("engine_output")
    if not isinstance(engine_output, dict):
        engine_output = {}
    extract_json = engine_output.get("extract_json")
    if not extract_json or not os.path.exists(extract_json):
        return {
            "schema": SCHEMA_ID, "status": STATUS_UNAVAILABLE, "exit_code": EXIT_UNAVAILABLE,
            "engine": engine, "intent": intent, "run_dir": run_dir,
            "reason": "router route for -Intent %s did not produce a per-entity "
                      "dwg_geometry_extract.v1 JSON (execution.engine_output.extract_json "
                      "missing); engine='ezdxf' currently only wires the aggregate-count "
                      "dxf_fast_secondary route (see module docstring) -- cannot certify a "
                      "full per-entity multiset from it" % intent,
            "engine_output_status": engine_output.get("status"),
        }

    try:
        extract = load_ir(extract_json)
    except (OSError, ValueError) as exc:
        return {
            "schema": SCHEMA_ID, "status": STATUS_UNAVAILABLE, "exit_code": EXIT_UNAVAILABLE,
            "engine": engine, "intent": intent, "run_dir": run_dir,
            "reason": "failed to read extract_json %r: %s: %s" % (extract_json, type(exc).__name__, exc),
        }

    try:
        oracle_ir = ir_from_extract(extract, extract.get("summary"), {
            "extractor": engine,
            "engine_tier": engine_output.get("winning_engine") or engine,
            "route": "dwg_truth_autocad" if engine == "accoreconsole" else "dxf_fast_secondary",
            "dwg_path": staged_dwg_path,
            "byte_size": os.path.getsize(staged_dwg_path) if os.path.exists(staged_dwg_path) else 0,
        })
    except Exception as exc:
        return {
            "schema": SCHEMA_ID, "status": STATUS_UNAVAILABLE, "exit_code": EXIT_UNAVAILABLE,
            "engine": engine, "intent": intent, "run_dir": run_dir,
            "reason": "ir_from_extract failed: %s: %s" % (type(exc).__name__, exc),
        }

    result = compare_multiset(oracle_ir, native_ir, supported_fields=supported_fields,
                              geometry_tolerance=geometry_tolerance)
    result["engine"] = engine
    result["intent"] = intent
    result["run_dir"] = run_dir
    return result


def _demo_entity(handle: str, layer: str = "0") -> Dict[str, Any]:
    return {
        "handle": handle, "class": "AcDbLine", "dxf_name": "LINE",
        "owner_handle": "1F", "space": "model", "layer": layer,
        "bbox": [0.0, 0.0, 0.0, 10.0, 0.0, 0.0],
        "geometry": {"kind": "line", "start": [0.0, 0.0, 0.0], "end": [10.0, 0.0, 0.0]},
        "source": {"extractor": "cross_oracle.selfdemo", "decoded": True},
    }


def _selftest() -> int:
    oracle = {"schema": IR_SCHEMA_ID, "entities": [_demo_entity("2A7"), _demo_entity("2A8", layer="WALLS")]}
    native = {"schema": IR_SCHEMA_ID, "entities": [_demo_entity("2A8", layer="WALLS"), _demo_entity("2A7")]}
    agree = compare_multiset(oracle, native)

    tampered_native = json.loads(json.dumps(native))
    tampered_native["entities"][0]["layer"] = "MOVED"
    disagree = compare_multiset(oracle, tampered_native)

    hollow_native = json.loads(json.dumps(native))
    del hollow_native["entities"][0]["layer"]
    tripwire = compare_multiset(oracle, hollow_native)

    print("== cross_oracle self-demo ==")
    print("agree     : status=%s exit=%d (expect ok/0)" % (agree["status"], agree["exit_code"]))
    print("disagree  : status=%s exit=%d (expect disagreement/7)" % (disagree["status"], disagree["exit_code"]))
    print("tripwire  : status=%s exit=%d (expect tripwire/4)" % (tripwire["status"], tripwire["exit_code"]))

    passed = (agree["status"] == STATUS_OK and agree["exit_code"] == EXIT_OK
              and disagree["status"] == STATUS_DISAGREEMENT and disagree["exit_code"] == EXIT_DISAGREEMENT
              and tripwire["status"] == STATUS_TRIPWIRE and tripwire["exit_code"] == EXIT_TRIPWIRE)
    print("RESULT    : %s" % ("PASS" if passed else "FAIL"))
    return 0 if passed else 1


def main(argv: Optional[Sequence[str]] = None) -> int:
    ap = argparse.ArgumentParser(
        description="cross_oracle: independent-engine multiset re-diff of a dwg_graph_ir.v1 pair "
                    "(F1.5 / v2-A1). With no arguments, runs a synthetic self-demo.")
    ap.add_argument("--oracle-ir", help="path to an independent-engine oracle IR JSON (dwg_graph_ir.v1)")
    ap.add_argument("--native-ir", help="path to the native-pipeline IR JSON to certify against")
    ap.add_argument("--staged-dwg", help="LIVE leg: staged regenerated DWG to re-extract via the router "
                                         "(requires --native-ir; wraps autocad-router.ps1)")
    ap.add_argument("--engine", choices=sorted(_ENGINE_INTENT), default="accoreconsole",
                    help="LIVE leg: which independent engine to wrap via autocad-router.ps1 "
                         "(-Intent dwg for accoreconsole, -Intent dxf for ezdxf)")
    ap.add_argument("--out", help="also write the result JSON to this path")
    args = ap.parse_args(argv)

    if args.staged_dwg:
        if not args.native_ir:
            print(json.dumps({"schema": SCHEMA_ID, "status": "blocked",
                              "reason": "--staged-dwg requires --native-ir"}, indent=2))
            return 2
        result = run_live_cross_oracle(args.staged_dwg, load_ir(args.native_ir), engine=args.engine)
    elif args.oracle_ir and args.native_ir:
        result = compare_multiset(load_ir(args.oracle_ir), load_ir(args.native_ir))
    elif args.oracle_ir or args.native_ir:
        print(json.dumps({"schema": SCHEMA_ID, "status": "blocked",
                          "reason": "both --oracle-ir and --native-ir are required together"}, indent=2))
        return 2
    else:
        return _selftest()

    text = json.dumps(result, ensure_ascii=False, indent=2)
    print(text)
    if args.out:
        _write_json(result, args.out)
    return int(result.get("exit_code", 1))


if __name__ == "__main__":
    sys.exit(main())
