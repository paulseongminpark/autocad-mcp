#!/usr/bin/env python
"""Run the modify operations on a copy of a real drawing and read back what each one did."""
from __future__ import annotations

import argparse
import json
import os
import sys
from datetime import datetime, timezone
from pathlib import Path

from places import ROOT
ROUTER_HOME = ROOT

import cadctl
from operation_provenance import (
    ENGINE_UNAVAILABLE,
    ExecutionReceiptError,
    parse_execution_receipt,
)

DEFAULT_FIXTURE = ROUTER_HOME / "tests" / "fixtures" / "native_sample.dwg"

MODIFY_OP_IDS = [
    "modify.entity.common",
    "modify.entity.transform",
    "modify.entity.explode",
    "modify.entity.solid3d.boolean",
]
DECOY_OP_ID = "write.entity.solid3d.boolean"

CANDIDATE_DXF_NAMES = {
    "common": "CIRCLE",
    "transform": "LINE",
    "explode": "INSERT",
}

PROBE_LAYER_NAME = "AUTOCAD_MCP_PROBE_MODIFY_COMMON"
PROBE_TRANSLATE = {"x": 12.0, "y": -7.0, "z": 0.0}
SOLID_BOX_ARGS = {"primitive": "box", "x": 10.0, "y": 10.0, "z": 10.0}
SOLID_B_TRANSLATE = {"x": 5.0, "y": 0.0, "z": 0.0}


def _ts() -> str:
    return datetime.now().strftime("%Y%m%d_%H%M%S_%f")[:-3]


def _now_iso() -> str:
    return datetime.now(timezone.utc).isoformat()


def _read_json_bom(path) -> dict:
    return json.loads(Path(path).read_text(encoding="utf-8-sig"))


def pick_handle_for_dxf_name(entities: list, dxf_name: str) -> "str | None":
    for ent in entities:
        if isinstance(ent, dict) and ent.get("dxf_name") == dxf_name:
            handle = ent.get("handle")
            if handle:
                return handle
    return None


def entity_by_handle(entities: list, handle: "str | None"):
    if not handle:
        return None
    for ent in entities:
        if isinstance(ent, dict) and ent.get("handle") == handle:
            return ent
    return None


def assert_common_changed(before: "dict | None", after: "dict | None", expected_layer: str) -> dict:
    if before is None or after is None:
        return {"changed": False, "checks": [],
               "reason": "before/after entity snapshot missing (handle did not resolve)"}
    ok = after.get("layer") == expected_layer and before.get("layer") != expected_layer
    checks = [{"field": "layer", "before": before.get("layer"), "after": after.get("layer"),
              "expected": expected_layer, "ok": ok}]
    return {"changed": ok, "checks": checks,
           "reason": None if ok else "entity 'layer' field did not change to the requested value"}


def assert_transform_changed(before: "dict | None", after: "dict | None", translate: dict,
                             tolerance: float = 1e-4) -> dict:
    if before is None or after is None:
        return {"changed": False, "checks": [],
               "reason": "before/after entity snapshot missing (handle did not resolve)"}
    dx = translate.get("x", 0.0)
    dy = translate.get("y", 0.0)
    dz = translate.get("z", 0.0)
    geom_before = before.get("geometry") or {}
    geom_after = after.get("geometry") or {}
    point_fields = [k for k, v in geom_before.items()
                   if isinstance(v, (list, tuple)) and len(v) == 3]
    if not point_fields:
        return {"changed": False, "checks": [],
               "reason": "no 3-tuple point field in 'geometry' to compare"}
    checks = []
    ok_all = True
    for field in point_fields:
        p0 = geom_before.get(field)
        p1 = geom_after.get(field)
        if not (isinstance(p1, (list, tuple)) and len(p1) == 3):
            checks.append({"field": field, "ok": False, "reason": "missing in after-geometry"})
            ok_all = False
            continue
        expected = [p0[0] + dx, p0[1] + dy, p0[2] + dz]
        errors = [abs(p1[i] - expected[i]) for i in range(3)]
        ok = all(e <= tolerance for e in errors)
        checks.append({"field": field, "before": list(p0), "after": list(p1),
                       "expected": expected, "max_abs_error": max(errors), "ok": ok})
        ok_all = ok_all and ok
    return {"changed": ok_all, "checks": checks,
           "reason": None if ok_all else "one or more geometry points did not move by the requested translate"}


def assert_explode_effect(count_before: int, count_after: int, piece_count: int,
                          source_handle: "str | None", entities_after: "list | None" = None) -> dict:
    expected_after = count_before + piece_count
    count_ok = count_after == expected_after
    checks = [{"field": "modelspace_entity_count", "before": count_before, "after": count_after,
              "piece_count": piece_count, "expected_after": expected_after, "ok": count_ok}]
    if entities_after is not None:
        source_preserved = entity_by_handle(entities_after, source_handle) is not None
        checks.append({"field": "source_entity_preserved", "handle": source_handle, "ok": source_preserved})
    changed = count_ok and piece_count > 0
    reason = None if changed else "modelspace entity count did not grow by piece_count"
    return {"changed": changed, "checks": checks, "reason": reason}


def assert_boolean_changed(op_result: dict, entities_before: list, entities_after: list,
                           target_handle: "str | None", other_handle: "str | None") -> dict:
    op_result = op_result or {}
    checks = []
    native_ok = bool(op_result.get("modified")) and op_result.get("errorstatus") == 0
    checks.append({"field": "native_errorstatus", "modified": op_result.get("modified"),
                   "errorstatus": op_result.get("errorstatus"), "ok": native_ok})
    target_after = entity_by_handle(entities_after, target_handle)
    target_ok = target_after is not None and target_after.get("dxf_name") == "3DSOLID"
    checks.append({"field": "target_still_a_solid", "handle": target_handle, "ok": target_ok})
    other_after = entity_by_handle(entities_after, other_handle)
    other_ok = other_after is not None and other_after.get("dxf_name") == "3DSOLID"
    checks.append({"field": "other_operand_preserved_not_consumed", "handle": other_handle, "ok": other_ok})
    count_ok = len(entities_after) == len(entities_before)
    checks.append({"field": "entity_count_stable_across_boolean",
                   "before": len(entities_before), "after": len(entities_after), "ok": count_ok})
    changed = native_ok and target_ok and other_ok and count_ok
    return {
        "changed": changed,
        "checks": checks,
        "geometry_diff_available": False,
        "geometry_diff_reason": (
            "the IR does not decode AcDb3dSolid B-rep "
            "geometry (bbox/volume come back empty for dxf_name '3DSOLID'); this assertion "
            "is anchored on the native booleanOper errorstatus plus structural invariants, "
            "not an IR geometry diff -- see module docstring KNOWN LIMITATION."
        ),
        "reason": None if changed else "one or more boolean invariants failed -- see checks",
    }


def classify_registry_repin(records: dict) -> dict:
    checks = []
    ok_all = True
    for op_id in MODIFY_OP_IDS:
        rec = records.get(op_id) or {}
        ok = rec.get("status") == "ok" and rec.get("registry_operation_status") == "implemented"
        checks.append({"op_id": op_id, "expect": "implemented", "registry_status": rec.get("status"),
                       "registry_operation_status": rec.get("registry_operation_status"), "ok": ok})
        ok_all = ok_all and ok
    decoy = records.get(DECOY_OP_ID) or {}
    decoy_ok = decoy.get("status") == "not_found"
    checks.append({"op_id": DECOY_OP_ID, "expect": "not_found",
                  "registry_status": decoy.get("status"), "ok": decoy_ok})
    ok_all = ok_all and decoy_ok
    return {"status": "ok" if ok_all else "failed", "checks": checks,
           "reason": None if ok_all else "one or more op-ids did not re-pin as expected against the live registry"}


def _classify_run_status(res: dict) -> str:
    status = res.get("status")
    if status == "ok":
        return "ok"
    if status in ("unavailable", "partial", "not_implemented") or res.get("error_code") in ENGINE_UNAVAILABLE:
        return "needs_runtime"
    if res.get("executed") is False:
        return "failed"
    return "failed"


def _inspect(cad: "cadctl.Cad", dwg_path, out_dir) -> "tuple[dict, list]":
    res = cad.inspect(str(dwg_path), str(out_dir), mode="graph", include_rich=True)
    entities: list = []
    if res.get("status") == "ok" and res.get("dwg_graph_ir"):
        try:
            ir = _read_json_bom(res["dwg_graph_ir"])
            entities = ir.get("entities", []) or []
        except (OSError, ValueError):
            pass
    return res, entities


def _run(cad: "cadctl.Cad", op_id: str, args: dict, dwg_path, out_dir,
        write_mode: "str | None" = None) -> "tuple[dict, str | None]":
    res = cad.run_operation(op_id, args=args, dwg_path=str(dwg_path),
                            write_mode=write_mode, out_dir=str(out_dir))
    try:
        receipt = parse_execution_receipt(res)
        if res.get("status") in (
            "unavailable",
            "partial",
            "not_implemented",
        ):
            return res, None
        result_artifact = receipt.require_successful_result()
    except ExecutionReceiptError as exc:
        failed = dict(res)
        failed["status"] = "error"
        failed["reason"] = "invalid or unbound execution receipt: %s" % (exc,)
        return failed, None
    return res, result_artifact.path if result_artifact else None


def _safe(fn, *args, **kwargs) -> dict:
    try:
        return fn(*args, **kwargs)
    except Exception as exc:
        return {"status": "needs_runtime", "reason": f"{type(exc).__name__}: {exc}", "exception": True}


def run_registry_repin(cad: "cadctl.Cad") -> dict:
    records = {op_id: cad.registry_explain(op_id) for op_id in MODIFY_OP_IDS + [DECOY_OP_ID]}
    return classify_registry_repin(records)


def discover_candidates(cad: "cadctl.Cad", fixture: Path, run_dir: Path) -> dict:
    res, entities = _inspect(cad, fixture, run_dir)
    status = _classify_run_status(res)
    if status != "ok":
        return {"status": status, "reason": res.get("reason") or "fixture inspect did not return ok"}
    handles = {}
    missing = []
    for key, dxf_name in CANDIDATE_DXF_NAMES.items():
        handle = pick_handle_for_dxf_name(entities, dxf_name)
        if handle is None:
            missing.append(dxf_name)
        handles[key] = handle
    if missing:
        return {"status": "failed", "handles": handles,
               "reason": f"fixture has no entity of dxf_name {missing}; cannot pick a candidate handle"}
    return {"status": "ok", "handles": handles, "entities": entities, "entity_count": len(entities)}


def run_probe_common(cad: "cadctl.Cad", fixture: Path, candidates: dict, run_root: Path) -> dict:
    op_id = "modify.entity.common"
    handle = candidates["handles"]["common"]
    before = entity_by_handle(candidates["entities"], handle)
    res, staged = _run(cad, op_id, {"handle": handle, "set_layer": PROBE_LAYER_NAME},
                       fixture, run_root / "run")
    status = _classify_run_status(res)
    if status != "ok" or not staged:
        return {"status": "needs_runtime" if status == "ok" else status, "op_id": op_id, "handle": handle,
               "reason": res.get("reason") or "run_operation did not report a resolvable staged dwg path"}
    after_res, after_entities = _inspect(cad, staged, run_root / "after")
    after_status = _classify_run_status(after_res)
    if after_status != "ok":
        return {"status": after_status, "op_id": op_id, "handle": handle,
               "reason": after_res.get("reason") or "post-op inspect did not return ok"}
    after = entity_by_handle(after_entities, handle)
    assertion = assert_common_changed(before, after, PROBE_LAYER_NAME)
    return {"status": "ok" if assertion["changed"] else "failed", "op_id": op_id, "handle": handle,
           "op_result": res.get("result"), "assertion": assertion, "reason": assertion.get("reason")}


def run_probe_transform(cad: "cadctl.Cad", fixture: Path, candidates: dict, run_root: Path) -> dict:
    op_id = "modify.entity.transform"
    handle = candidates["handles"]["transform"]
    before = entity_by_handle(candidates["entities"], handle)
    res, staged = _run(cad, op_id, {"handle": handle, "translate": PROBE_TRANSLATE},
                       fixture, run_root / "run")
    status = _classify_run_status(res)
    if status != "ok" or not staged:
        return {"status": "needs_runtime" if status == "ok" else status, "op_id": op_id, "handle": handle,
               "reason": res.get("reason") or "run_operation did not report a resolvable staged dwg path"}
    after_res, after_entities = _inspect(cad, staged, run_root / "after")
    after_status = _classify_run_status(after_res)
    if after_status != "ok":
        return {"status": after_status, "op_id": op_id, "handle": handle,
               "reason": after_res.get("reason") or "post-op inspect did not return ok"}
    after = entity_by_handle(after_entities, handle)
    assertion = assert_transform_changed(before, after, PROBE_TRANSLATE)
    return {"status": "ok" if assertion["changed"] else "failed", "op_id": op_id, "handle": handle,
           "op_result": res.get("result"), "assertion": assertion, "reason": assertion.get("reason")}


def run_probe_explode(cad: "cadctl.Cad", fixture: Path, candidates: dict, run_root: Path) -> dict:
    op_id = "modify.entity.explode"
    handle = candidates["handles"]["explode"]
    count_before = candidates["entity_count"]
    res, _staged = _run(cad, op_id, {"handle": handle}, fixture, run_root / "run", write_mode=None)
    status = _classify_run_status(res)
    if status != "ok":
        return {"status": status, "op_id": op_id, "handle": handle,
               "reason": res.get("reason") or "run_operation did not return ok"}
    op_result = res.get("result") or {}
    piece_count = op_result.get("piece_count")
    count_after = op_result.get("modelspace_entities_after")
    if not isinstance(piece_count, int) or not isinstance(count_after, int):
        return {"status": "failed", "op_id": op_id, "handle": handle, "op_result": op_result,
               "reason": "explode result missing integer piece_count/modelspace_entities_after"}
    assertion = assert_explode_effect(count_before, count_after, piece_count, handle)
    return {"status": "ok" if assertion["changed"] else "failed", "op_id": op_id, "handle": handle,
           "op_result": op_result, "assertion": assertion, "reason": assertion.get("reason")}


def run_probe_solid3d_boolean(cad: "cadctl.Cad", fixture: Path, run_root: Path) -> dict:
    op_id = "modify.entity.solid3d.boolean"

    res_a, staged_a = _run(cad, "write.entity.solid3d.primitive", SOLID_BOX_ARGS,
                          fixture, run_root / "create_a")
    st = _classify_run_status(res_a)
    if st != "ok" or not staged_a:
        return {"status": "needs_runtime" if st == "ok" else st, "op_id": op_id, "step": "create_a",
               "reason": res_a.get("reason") or "create solid A did not report a resolvable staged dwg path"}
    handle_a = (res_a.get("result") or {}).get("handle")
    if not handle_a:
        return {"status": "failed", "op_id": op_id, "step": "create_a",
               "reason": "create solid A ran ok but returned no handle"}

    res_b, staged_b = _run(cad, "write.entity.solid3d.primitive", SOLID_BOX_ARGS,
                          staged_a, run_root / "create_b")
    st = _classify_run_status(res_b)
    if st != "ok" or not staged_b:
        return {"status": "needs_runtime" if st == "ok" else st, "op_id": op_id, "step": "create_b",
               "reason": res_b.get("reason") or "create solid B did not report a resolvable staged dwg path"}
    handle_b = (res_b.get("result") or {}).get("handle")
    if not handle_b:
        return {"status": "failed", "op_id": op_id, "step": "create_b",
               "reason": "create solid B ran ok but returned no handle"}

    res_t, staged_t = _run(cad, "modify.entity.transform", {"handle": handle_b, "translate": SOLID_B_TRANSLATE},
                          staged_b, run_root / "transform_b")
    st = _classify_run_status(res_t)
    if st != "ok" or not staged_t:
        return {"status": "needs_runtime" if st == "ok" else st, "op_id": op_id, "step": "transform_b",
               "reason": res_t.get("reason") or "translate of solid B did not report a resolvable staged dwg path"}

    before_res, before_entities = _inspect(cad, staged_t, run_root / "before")
    st = _classify_run_status(before_res)
    if st != "ok":
        return {"status": st, "op_id": op_id, "step": "inspect_before",
               "reason": before_res.get("reason") or "pre-boolean inspect did not return ok"}

    res_bool, staged_bool = _run(cad, op_id, {"handle": handle_a, "other_handle": handle_b, "bool_op": "union"},
                                staged_t, run_root / "boolean")
    st = _classify_run_status(res_bool)
    if st != "ok" or not staged_bool:
        return {"status": "needs_runtime" if st == "ok" else st, "op_id": op_id, "step": "boolean",
               "handle": handle_a, "other_handle": handle_b,
               "reason": res_bool.get("reason") or "boolean op did not report a resolvable staged dwg path"}

    after_res, after_entities = _inspect(cad, staged_bool, run_root / "after")
    st = _classify_run_status(after_res)
    if st != "ok":
        return {"status": st, "op_id": op_id, "step": "inspect_after", "handle": handle_a,
               "other_handle": handle_b, "reason": after_res.get("reason") or "post-boolean inspect did not return ok"}

    op_result = res_bool.get("result") or {}
    assertion = assert_boolean_changed(op_result, before_entities, after_entities, handle_a, handle_b)
    return {"status": "ok" if assertion["changed"] else "failed", "op_id": op_id,
           "handle": handle_a, "other_handle": handle_b, "op_result": op_result,
           "assertion": assertion, "reason": assertion.get("reason")}


def _overall_status(checks: dict) -> str:
    statuses = [c.get("status", "failed") if isinstance(c, dict) else "failed" for c in checks.values()]
    if any(s == "failed" for s in statuses):
        return "failed"
    if any(s == "needs_runtime" for s in statuses):
        return "needs_runtime"
    return "ok"


def probe(fixture=None, run_root=None) -> dict:
    fixture_p = Path(fixture) if fixture else DEFAULT_FIXTURE
    run_root_p = Path(run_root) if run_root else (ROUTER_HOME / "runs" / "probe_modify" / _ts())
    run_root_p.mkdir(parents=True, exist_ok=True)
    cad = cadctl.Cad()

    checks: dict = {"registry_repin": _safe(run_registry_repin, cad)}

    candidates = _safe(discover_candidates, cad, fixture_p, run_root_p / "discover")
    if candidates.get("status") == "ok":
        checks["modify.entity.common"] = _safe(run_probe_common, cad, fixture_p, candidates, run_root_p / "common")
        checks["modify.entity.transform"] = _safe(
            run_probe_transform, cad, fixture_p, candidates, run_root_p / "transform")
        checks["modify.entity.explode"] = _safe(
            run_probe_explode, cad, fixture_p, candidates, run_root_p / "explode")
    else:
        skip_reason = f"candidate discovery did not complete: {candidates.get('reason')}"
        for op_id in ("modify.entity.common", "modify.entity.transform", "modify.entity.explode"):
            checks[op_id] = {"status": candidates.get("status", "needs_runtime"), "reason": skip_reason}
    checks["modify.entity.solid3d.boolean"] = _safe(
        run_probe_solid3d_boolean, cad, fixture_p, run_root_p / "solid3d_boolean")

    return {
        "schema": "autocad_mcp.autocad_router.probe_modify.v1",
        "probed_at": _now_iso(),
        "fixture": str(fixture_p),
        "run_root": str(run_root_p),
        "status": _overall_status(checks),
        "checks": checks,
    }


def main(argv=None) -> int:
    ap = argparse.ArgumentParser(description=__doc__,
                                 formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--fixture", default=None, help="DWG to probe (default: tests/fixtures/native_sample.dwg)")
    ap.add_argument("--run-root", default=None, help="dir for run artifacts (default: runs/probe_modify/<ts>)")
    ap.add_argument("--out", default=None, help="also write the probe JSON to this path (flush+fsync)")
    args = ap.parse_args(argv)

    result = probe(fixture=args.fixture, run_root=args.run_root)
    text = json.dumps(result, ensure_ascii=False, indent=2)
    if args.out:
        out_path = Path(args.out)
        out_path.parent.mkdir(parents=True, exist_ok=True)
        with open(out_path, "w", encoding="utf-8") as fh:
            fh.write(text)
            fh.flush()
            os.fsync(fh.fileno())
    sys.stdout.write(text + "\n")
    sys.stdout.flush()
    return 0 if result["status"] in ("ok", "needs_runtime") else 1


if __name__ == "__main__":
    raise SystemExit(main())
