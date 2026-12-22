#!/usr/bin/env python3
from __future__ import annotations

import argparse
import json
import os
import sys
from typing import Any, Dict, List, Optional

from places import ROOT
_ROUTER_HOME = str(ROOT)

NOISE_FLOOR_SCHEMA_ID = "autocad_mcp.extractor_noise_floor.v1"
IR_SCHEMA_ID = "autocad_mcp.dwg_graph_ir.v1"

_JSON_ENCODING = "utf-8-sig"

DEFAULT_TOLERANCE = 1e-6

_ENTITY_SCALAR_FIELDS = ("layer", "dxf_name")
_ENTITY_NESTED_FIELDS = ("bbox", "geometry")


def _import_optional(module_name: str):
    try:
        return __import__(module_name)
    except Exception:
        return None


def load_ir(path) -> Dict[str, Any]:
    with open(path, "r", encoding=_JSON_ENCODING) as fh:
        return json.load(fh)


def write_report(report: Dict[str, Any], path) -> str:
    parent = os.path.dirname(os.path.abspath(path))
    if parent and not os.path.isdir(parent):
        os.makedirs(parent, exist_ok=True)
    with open(path, "w", encoding="utf-8") as fh:
        fh.write(json.dumps(report, ensure_ascii=False, indent=2))
        fh.write("\n")
    return str(path)


def _leaf_path(parts: List[str]) -> str:
    return ".".join(parts) if parts else "$"


def _walk_leaves(pre: Any, post: Any, parts: List[str], out: List[Dict[str, Any]]) -> None:
    if isinstance(pre, bool) or isinstance(post, bool):
        if pre != post:
            out.append({"path": _leaf_path(parts), "kind": "scalar",
                       "before": pre, "after": post})
        return
    if isinstance(pre, (int, float)) and isinstance(post, (int, float)):
        if pre != post:
            out.append({"path": _leaf_path(parts), "kind": "numeric",
                       "before": pre, "after": post, "delta": abs(pre - post)})
        return
    if isinstance(pre, dict) and isinstance(post, dict):
        for k in sorted(set(pre) | set(post), key=str):
            if k not in pre or k not in post:
                out.append({"path": _leaf_path(parts + [str(k)]), "kind": "structural",
                           "before": pre.get(k, "<absent>"), "after": post.get(k, "<absent>")})
                continue
            _walk_leaves(pre[k], post[k], parts + [str(k)], out)
        return
    if isinstance(pre, (list, tuple)) and isinstance(post, (list, tuple)):
        if len(pre) != len(post):
            out.append({"path": _leaf_path(parts), "kind": "structural",
                       "before": "len=%d" % len(pre), "after": "len=%d" % len(post)})
            return
        for i, (a, b) in enumerate(zip(pre, post)):
            _walk_leaves(a, b, parts + [str(i)], out)
        return
    if pre != post:
        kind = "scalar" if type(pre) is type(post) else "structural"
        out.append({"path": _leaf_path(parts), "kind": kind, "before": pre, "after": post})


def diff_leaves(ir_a: Dict[str, Any], ir_b: Dict[str, Any]) -> List[Dict[str, Any]]:
    cad_diff = _import_optional("cad_diff")
    if cad_diff is None or not hasattr(cad_diff, "index_entities_by_handle"):
        raise RuntimeError("cad_diff.index_entities_by_handle unavailable (sibling module missing)")

    by_handle_a, problems_a = cad_diff.index_entities_by_handle(ir_a or {})
    by_handle_b, problems_b = cad_diff.index_entities_by_handle(ir_b or {})
    handles_a = set(by_handle_a)
    handles_b = set(by_handle_b)

    leaves: List[Dict[str, Any]] = []

    for h in sorted(handles_a - handles_b):
        leaves.append({"handle": h, "path": "$entity", "kind": "structural",
                       "before": "present", "after": "<absent>"})
    for h in sorted(handles_b - handles_a):
        leaves.append({"handle": h, "path": "$entity", "kind": "structural",
                       "before": "<absent>", "after": "present"})

    for h in sorted(handles_a & handles_b):
        ea, eb = by_handle_a[h], by_handle_b[h]
        for field in _ENTITY_SCALAR_FIELDS:
            va, vb = ea.get(field), eb.get(field)
            if va != vb:
                leaves.append({"handle": h, "path": field, "kind": "scalar",
                               "before": va, "after": vb})
        for field in _ENTITY_NESTED_FIELDS:
            sub: List[Dict[str, Any]] = []
            _walk_leaves(ea.get(field), eb.get(field), [field], sub)
            for rec in sub:
                rec["handle"] = h
                leaves.append(rec)

    for label, problems in (("ir_a", problems_a), ("ir_b", problems_b)):
        for p in problems:
            leaves.append({"handle": None, "path": "$join", "kind": "join_problem",
                          "before": None, "after": None, "detail": "%s: %s" % (label, p)})

    return leaves


def measure_noise_floor(ir_a: Dict[str, Any], ir_b: Dict[str, Any]) -> Dict[str, Any]:
    leaves = diff_leaves(ir_a, ir_b)
    numeric = [l for l in leaves if l["kind"] == "numeric"]
    non_numeric = [l for l in leaves if l["kind"] != "numeric"]

    noise_floor = max((l["delta"] for l in numeric), default=0.0)
    worst = sorted(numeric, key=lambda l: -l["delta"])[:10]

    return {
        "noise_floor": noise_floor,
        "leaf_count": len(leaves),
        "numeric_leaf_count": len(numeric),
        "non_numeric_leaf_count": len(non_numeric),
        "entity_count_a": len((ir_a or {}).get("entities") or []),
        "entity_count_b": len((ir_b or {}).get("entities") or []),
        "worst_leaves": worst,
        "non_numeric_leaves": non_numeric[:10],
    }


def assert_extractor_deterministic(measurement: Dict[str, Any]) -> bool:
    return measurement["leaf_count"] == 0


def tolerance_exceeds_noise(noise_floor: float, tol: float) -> bool:
    return (2.0 * tol) > noise_floor


def assert_tolerance_safe(measurement: Dict[str, Any], tol: float) -> bool:
    if measurement["non_numeric_leaf_count"] > 0:
        return False
    return tolerance_exceeds_noise(measurement["noise_floor"], tol)


def run_probe(ir_a: Dict[str, Any], ir_b: Dict[str, Any],
              tol: float = DEFAULT_TOLERANCE) -> Dict[str, Any]:
    measurement = measure_noise_floor(ir_a, ir_b)
    deterministic = assert_extractor_deterministic(measurement)
    tol_safe = assert_tolerance_safe(measurement, tol)
    passed = deterministic and tol_safe

    note: Optional[str] = None
    if not deterministic:
        if measurement["non_numeric_leaf_count"] > 0:
            note = ("extractor is NON-DETERMINISTIC: %d non-numeric leaf(ves) differ "
                    "(structural/scalar/added-removed/join) between the two extracts "
                    "of the SAME unchanged DWG -- no geometry-basis claim is "
                    "falsifiable until fixed (WAVE-0 blocker, PLAN F11 / R4-12)."
                    % measurement["non_numeric_leaf_count"])
        else:
            note = ("extractor is NON-DETERMINISTIC: noise_floor=%r (!= 0) across %d "
                    "numeric leaf(ves) -- no geometry-basis claim is falsifiable "
                    "until fixed (WAVE-0 blocker, PLAN F11 / R4-12)."
                    % (measurement["noise_floor"], measurement["numeric_leaf_count"]))
    elif not tol_safe:
        note = ("2*tol (%r) <= noise_floor (%r): the configured geometry tolerance has "
                "no safety margin over the measured extractor noise floor (R4-12)."
                % (2.0 * tol, measurement["noise_floor"]))

    return {
        "schema": NOISE_FLOOR_SCHEMA_ID,
        "status": "PASS" if passed else "FAIL",
        "tol": tol,
        "noise_floor": measurement["noise_floor"],
        "extractor_deterministic": deterministic,
        "tolerance_safe_2x": tol_safe,
        "wave0_blocker": not passed,
        "note": note,
        "measurement": measurement,
    }


def extract_twice(dwg_path: str, out_dir: str, cad=None) -> Dict[str, Any]:
    cadctl = _import_optional("cadctl")
    if cadctl is None or not hasattr(cadctl, "Cad"):
        return {"status": "not_implemented",
               "reason": "cadctl.Cad unavailable (sibling module missing)"}

    cad = cad or cadctl.Cad()
    out_dir_p = os.path.abspath(out_dir)
    run_a_dir = os.path.join(out_dir_p, "run_a")
    run_b_dir = os.path.join(out_dir_p, "run_b")

    env_a = cad.inspect(str(dwg_path), run_a_dir)
    env_b = cad.inspect(str(dwg_path), run_b_dir)

    ir_path_a = env_a.get("dwg_graph_ir")
    ir_path_b = env_b.get("dwg_graph_ir")
    ok = bool(env_a.get("status") == "ok" and env_b.get("status") == "ok"
              and ir_path_a and ir_path_b)

    return {
        "status": "ok" if ok else "unavailable",
        "reason": None if ok else "one or both live extractions did not return status=ok",
        "run_a": env_a,
        "run_b": env_b,
        "ir_path_a": ir_path_a,
        "ir_path_b": ir_path_b,
    }


def run_live_probe(dwg_path: str, out_dir: str, tol: float = DEFAULT_TOLERANCE,
                   cad=None) -> Dict[str, Any]:
    extraction = extract_twice(dwg_path, out_dir, cad=cad)
    if extraction["status"] != "ok":
        return {
            "schema": NOISE_FLOOR_SCHEMA_ID,
            "status": extraction["status"],
            "reason": extraction.get("reason"),
            "extraction": extraction,
        }
    ir_a = load_ir(extraction["ir_path_a"])
    ir_b = load_ir(extraction["ir_path_b"])
    report = run_probe(ir_a, ir_b, tol=tol)
    report["extraction"] = extraction
    return report


def _selftest() -> int:
    ir_builder = _import_optional("ir_builder")
    if ir_builder is None or not hasattr(ir_builder, "make_fixture_ir"):
        print("== extractor_noise_floor self-demo (F11) ==")
        print("ir_builder.make_fixture_ir unavailable -> NOT_IMPLEMENTED (no fake PASS)")
        return 3

    ir_a = ir_builder.make_fixture_ir()
    ir_b = json.loads(json.dumps(ir_a))

    report = run_probe(ir_a, ir_b)

    print("== extractor_noise_floor self-demo (F11) ==")
    print("schema                  : %s" % report["schema"])
    print("entities (a/b)          : %d/%d" % (report["measurement"]["entity_count_a"],
                                               report["measurement"]["entity_count_b"]))
    print("noise_floor             : %r" % report["noise_floor"])
    print("extractor_deterministic : %s" % report["extractor_deterministic"])
    print("tolerance_safe_2x (tol=%r) : %s" % (report["tol"], report["tolerance_safe_2x"]))
    print("RESULT                  : %s" % report["status"])

    return 0 if report["status"] == "PASS" else 1


def main(argv: Optional[List[str]] = None) -> int:
    ap = argparse.ArgumentParser(
        prog="extractor_noise_floor.py",
        description="F11 WAVE-0 blocker: measure the extractor's run-to-run "
                    "noise floor and assert it against the geometry tolerance "
                    "(emits autocad_mcp.extractor_noise_floor.v1).")
    ap.add_argument("--dwg", default=None,
                    help="LIVE mode: DWG path, extracted twice via cadctl.Cad.inspect")
    ap.add_argument("--out", default=None,
                    help="LIVE mode: required run directory for the two extractions "
                         "and the report; OFFLINE mode: optional report-only dir")
    ap.add_argument("--ir-a", dest="ir_a", default=None,
                    help="OFFLINE mode: first already-extracted dwg_graph_ir.json")
    ap.add_argument("--ir-b", dest="ir_b", default=None,
                    help="OFFLINE mode: second already-extracted dwg_graph_ir.json")
    ap.add_argument("--tol", type=float, default=DEFAULT_TOLERANCE,
                    help="production geometry tolerance to safety-check against "
                         "(default: %r, mirrors cad_diff.DEFAULT_GEOMETRY_TOLERANCE)"
                         % DEFAULT_TOLERANCE)
    args = ap.parse_args(argv)

    if args.dwg is None and args.ir_a is None and args.ir_b is None:
        return _selftest()

    if args.dwg:
        if not args.out:
            ap.error("--dwg (LIVE mode) requires --out <run dir>")
            return 2
        report = run_live_probe(args.dwg, args.out, tol=args.tol)
    elif args.ir_a and args.ir_b:
        report = run_probe(load_ir(args.ir_a), load_ir(args.ir_b), tol=args.tol)
    else:
        ap.error("offline mode requires BOTH --ir-a and --ir-b")
        return 2

    text = json.dumps(report, ensure_ascii=False, indent=2)
    if args.out:
        write_report(report, os.path.join(args.out, "noise_floor_report.json"))
    print(text)

    status = report.get("status")
    if status == "PASS":
        return 0
    if status in ("not_implemented", "unavailable"):
        return 3
    return 1


if __name__ == "__main__":
    sys.exit(main())
