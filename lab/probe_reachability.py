#!/usr/bin/env python
"""Run every implemented operation on a copy of a drawing and class how far each one gets."""
from __future__ import annotations

import argparse
import json
import os
import subprocess
import sys
import time
from datetime import datetime, timezone
from pathlib import Path

from places import LAB, ROOT
_THIS_FILE = LAB / "probe_reachability.py"
ROUTER_HOME = ROOT

import cadctl
from operation_provenance import (
    ENGINE_UNAVAILABLE,
    ExecutionReceiptError,
    parse_execution_receipt,
)

OPERATIONS = ROUTER_HOME / "config" / "operations.json"
DEFAULT_DWG = ROUTER_HOME / "tests" / "fixtures" / "native_sample.dwg"
DEFAULT_OUT = LAB / "measure" / "reachable_matrix.jsonl"
MATRIX_SCHEMA = "autocad_mcp.cados.reachable_matrix_row.v1"
DEFAULT_TIMEOUT_SEC = 120.0

EXIT_OK = 0
EXIT_ORIGINAL_MUTATED = 3

RUNNABLE = "RUNNABLE"
RUNNABLE_BUT_DEGENERATE = "RUNNABLE_BUT_DEGENERATE"
REACHABLE = "REACHABLE"
OPERATION_NOT_IMPLEMENTED = "OPERATION_NOT_IMPLEMENTED"
BLOCKED_BY_POLICY = "BLOCKED_BY_POLICY"
CRASH = "CRASH"
ATTENDED_ONLY = "ATTENDED_ONLY"
ALL_CLASSES = (
    RUNNABLE, RUNNABLE_BUT_DEGENERATE, REACHABLE, OPERATION_NOT_IMPLEMENTED,
    BLOCKED_BY_POLICY, CRASH, ATTENDED_ONLY,
)

V2_A4_REQUIRED_OPS = (
    "write.entity.text",
    "write.entity.mtext",
    "write.entity.polyline",
    "write.entity.dim.rotated",
)


class OriginalMutatedError(RuntimeError):
    pass


class RuntimeAvailabilityError(RuntimeError):
    pass


def load_registry(path: Path | str = OPERATIONS) -> dict:
    return json.loads(Path(path).read_text(encoding="utf-8-sig"))


def load_operations(path: Path | str = OPERATIONS, *, status: str | None = "implemented") -> list[dict]:
    ops = load_registry(path).get("operations") or []
    if status is None:
        return list(ops)
    return [o for o in ops if o.get("status") == status]


def is_write_original_only(op: dict) -> bool:
    return {op.get("write_mode"), *op.get("also", [])} <= {"write_original", "original"}


def policy_preclassify(op: dict) -> str | None:
    if op.get("status") != "implemented":
        return OPERATION_NOT_IMPLEMENTED
    if is_write_original_only(op):
        return BLOCKED_BY_POLICY
    return None


def _policy_note(op: dict, cls: str) -> str:
    if cls == OPERATION_NOT_IMPLEMENTED:
        return f"registry status={op.get('status')!r} (not 'implemented')"
    if is_write_original_only(op):
        return "only write_mode is write_original -- refused (the original DWG is READ-ONLY)"
    return ""


_F1_LAYER = "AUTOCAD_MCP_F1_PROBE"

FIXTURES: dict[str, dict] = {
    "write.entity.text": {
        "args": {"layer": _F1_LAYER, "text": "AUTOCAD_MCP_F1_PROBE_TEXT",
                 "position": {"x": 0.0, "y": 0.0, "z": 0.0}, "height": 2.5},
        "evidence": "the C++ engine's m08h_handlers.inc "
                    "(write.entity.text: layer/text/position/height keys, m08hDispatch)",
    },
    "write.entity.mtext": {
        "args": {"layer": _F1_LAYER, "text": "AUTOCAD_MCP_F1_PROBE_MTEXT",
                 "position": {"x": 0.0, "y": 10.0, "z": 0.0}, "height": 2.5},
        "evidence": "the C++ engine's m08h_handlers.inc "
                    "(write.entity.mtext: layer/text/position/height keys, m08hDispatch)",
    },
    "write.entity.polyline": {
        "args": {"layer": _F1_LAYER, "points": [
            {"x": 0.0, "y": 0.0}, {"x": 5.0, "y": 0.0}, {"x": 5.0, "y": 5.0},
        ]},
        "evidence": "the C++ engine's m08g_handlers.inc "
                    "(write.entity.polyline/polyline2d: 'points':[{x,y[,bulge]}], "
                    "requires >=2 or MISSING_ARG)",
    },
    "write.entity.dim.rotated": {
        "args": {"layer": _F1_LAYER, "dim_text": "", "rotation": 0.0,
                 "xline1": {"x": 0.0, "y": 0.0, "z": 0.0},
                 "xline2": {"x": 10.0, "y": 0.0, "z": 0.0},
                 "dim_line": {"x": 0.0, "y": 5.0, "z": 0.0}},
        "evidence": "the C++ engine's m08h_handlers.inc "
                    "(write.entity.dim.rotated requires xline1/xline2/dim_line points; "
                    "PLAN.md PART 0 sec 0.1 [V]: MISSING_ARG 'needs xline1,xline2,dim_line' on {})",
    },
    "write.entity.arc": {
        "args": {"layer": _F1_LAYER, "center": {"x": 5.0, "y": 5.0, "z": 0.0},
                 "radius": 2.5, "start_angle": 0.0, "end_angle": 3.14159265},
        "evidence": "the C++ engine's m08g_handlers.inc "
                    "(write.entity.arc: center/radius/start_angle/end_angle keys); "
                    "PLAN.md PART 0 sec 0.1 [V]: full-arg create is HONEST (control)",
    },
    "write.entity.ellipse": {
        "args": {"layer": _F1_LAYER, "center": {"x": 0.0, "y": 0.0, "z": 0.0},
                 "major_axis": {"x": 4.0, "y": 0.0, "z": 0.0}, "radius_ratio": 0.5},
        "evidence": "the C++ engine's m08g_handlers.inc "
                    "(write.entity.ellipse: center/normal/major_axis/radius_ratio keys)",
    },
    "write.entity.mpolygon": {
        "args": {"layer": _F1_LAYER, "points": [
            {"x": 0.0, "y": 0.0}, {"x": 8.0, "y": 0.0},
            {"x": 8.0, "y": 8.0}, {"x": 0.0, "y": 8.0},
        ]},
        "evidence": "the C++ engine's m08g_handlers.inc "
                    "(write.entity.mpolygon: m08gRead2dVertices 'points':[{x,y}] + layer; "
                    "append-shell-first then appendMPolygonLoop(closed=true) per a0-engineprep "
                    "409 fix; AcMPolygonObj26.dbx engine-load in-handler per wA-cert)",
    },
    "write.entity.line": {
        "args": {"layer": _F1_LAYER, "start": {"x": 1.0, "y": 2.0, "z": 0.0},
                 "end": {"x": 11.0, "y": 12.0, "z": 0.0}},
        "evidence": "test_native/job_line_create.json (existing working fixture)",
    },
    "write.entity.circle": {
        "args": {"layer": _F1_LAYER, "center": {"x": 12.0, "y": 14.0, "z": 0.0}, "radius": 3.5},
        "evidence": "test_native/job_circle_create.json (existing working fixture)",
    },
    "write.layer.create": {
        "args": {"name": "AUTOCAD_MCP_F1_PROBE_LAYER", "color_index": 3},
        "evidence": "test_native/job_layer_create.json (existing working fixture)",
    },
    "write.block.simple_create": {
        "args": {"name": "AUTOCAD_MCP_F1_PROBE_BLOCK"},
        "evidence": "test_native/job_block_create.json (existing working fixture)",
    },
    "extend.customobject.create": {
        "args": {"key": "AUTOCAD_MCP_F1_PROBE_KEY", "value": 42},
        "evidence": "test_native/job_record_create.json (existing working fixture)",
    },
    "extend.customclass.create": {
        "args": {"center": {"x": 10.0, "y": 20.0, "z": 0.0}, "size": 5.0},
        "evidence": "test_native/job_create_args.json (existing working fixture)",
    },
    "write.xdata.set": {
        "args": {"app": "AUTOCAD_MCPF1PROBE", "value": "f1-probe-xdata"},
        "evidence": "test_native/job_xdata_set.json (existing working fixture)",
    },
    "write.xrecord.set": {
        "args": {"dictionary": "AUTOCAD_MCP_F1_PROBE", "key": "f1_probe_key", "value": "f1-probe-value"},
        "evidence": "test_native/job_xrecord_set.json (existing working fixture)",
    },
    "write.dimstyle.create": {
        "args": {"name": "AUTOCAD_MCP_F1_PROBE_DIMSTYLE", "dimtxt": 3.25,
                 "dimgap": 0.625, "dimclrd": 2},
        "evidence": "the C++ engine's NativeJob.cpp "
                    "(write.dimstyle.create: name/dimtxt/dimgap/dimclrd keys)",
    },
    "write.entity.attribdef": {
        "args": {"layer": _F1_LAYER, "position": {"x": 3.0, "y": 4.0, "z": 0.0},
                 "text": "AUTOCAD_MCP_F1_ATTRIB", "tag": "F1TAG",
                 "prompt": "Enter F1 value", "height": 2.25},
        "evidence": "the C++ engine's m08g_handlers.inc "
                    "(write.entity.attribdef: layer/position/text/tag/prompt/height keys)",
    },
    "write.entity.face": {
        "args": {"layer": _F1_LAYER,
                 "p0": {"x": 2.0, "y": 1.0, "z": 0.0},
                 "p1": {"x": 6.0, "y": 1.0, "z": 0.0},
                 "p2": {"x": 5.5, "y": 4.5, "z": 1.0},
                 "p3": {"x": 1.5, "y": 4.0, "z": 0.5}},
        "evidence": "the C++ engine's m08g_handlers.inc "
                    "(write.entity.face: layer/p0/p1/p2/p3 keys)",
    },
    "write.entity.nurbsurface": {
        "args": {"layer": _F1_LAYER, "width": 4.0, "height": 2.5},
        "evidence": "the C++ engine's m08g_handlers.inc "
                    "(write.entity.nurbsurface: layer/width/height keys)",
    },
    "write.entity.point": {
        "args": {"layer": _F1_LAYER, "position": {"x": 3.5, "y": 4.5, "z": 0.0}},
        "evidence": "the C++ engine's m08g_handlers.inc "
                    "(write.entity.point: layer/position keys)",
    },
    "write.entity.ray": {
        "args": {"layer": _F1_LAYER, "base": {"x": 2.0, "y": 3.0, "z": 0.0},
                 "direction": {"x": 0.0, "y": 1.0, "z": 1.0}},
        "evidence": "the C++ engine's m08g_handlers.inc "
                    "(write.entity.ray: layer/base/direction keys)",
    },
    "write.entity.shape": {
        "args": {"layer": _F1_LAYER, "position": {"x": 4.0, "y": 6.0, "z": 0.0},
                 "size": 2.25, "rotation": 0.5, "width_factor": 0.75,
                 "shape_number": 3, "name": "AUTOCAD_MCP_F1_PROBE_SHAPE"},
        "evidence": "the C++ engine's m08g_handlers.inc "
                    "(write.entity.shape: layer/position/size/rotation/width_factor/"
                    "shape_number/name keys)",
    },
    "write.entity.solid2d": {
        "args": {"layer": _F1_LAYER,
                 "p0": {"x": 1.0, "y": 1.0, "z": 0.0},
                 "p1": {"x": 4.5, "y": 1.0, "z": 0.0},
                 "p2": {"x": 5.0, "y": 3.5, "z": 0.0},
                 "p3": {"x": 0.5, "y": 3.0, "z": 0.0}},
        "evidence": "the C++ engine's m08g_handlers.inc "
                    "(write.entity.solid2d: layer/p0/p1/p2/p3 keys)",
    },
    "write.entity.solid3d.extrude": {
        "args": {"layer": _F1_LAYER, "width": 2.5, "depth": 1.25, "height": 4.0},
        "evidence": "the C++ engine's m08g_handlers.inc "
                    "(write.entity.solid3d.extrude: layer/width/depth/height keys)",
    },
    "write.entity.solid3d.primitive": {
        "args": {"layer": _F1_LAYER, "primitive": "wedge",
                 "x": 2.0, "y": 1.5, "z": 3.5},
        "evidence": "the C++ engine's m08g_handlers.inc "
                    "(write.entity.solid3d.primitive: layer/primitive/x/y/z keys)",
    },
    "write.entity.solid3d.revolve": {
        "args": {"layer": _F1_LAYER, "width": 1.25, "height": 2.75, "angle": 4.71238898},
        "evidence": "the C++ engine's m08g_handlers.inc "
                    "(write.entity.solid3d.revolve: layer/width/height/angle keys)",
    },
    "write.entity.solid3d.sweep": {
        "args": {"layer": _F1_LAYER, "width": 0.6, "height": 0.4, "length": 4.5},
        "evidence": "the C++ engine's m08g_handlers.inc "
                    "(write.entity.solid3d.sweep: layer/width/height/length keys)",
    },
    "write.entity.subdmesh": {
        "args": {"layer": _F1_LAYER, "x_len": 2.5, "y_len": 1.5, "z_len": 3.0},
        "evidence": "the C++ engine's m08g_handlers.inc "
                    "(write.entity.subdmesh: layer/x_len/y_len/z_len keys)",
    },
    "write.entity.surface": {
        "args": {"layer": _F1_LAYER, "width": 3.0, "height": 2.0},
        "evidence": "the C++ engine's m08g_handlers.inc "
                    "(write.entity.surface: layer/width/height keys)",
    },
    "write.entity.table": {
        "args": {"layer": _F1_LAYER, "text": "AUTOCAD_MCP_F1_PROBE_TABLE",
                 "position": {"x": 5.0, "y": 5.0, "z": 0.0},
                 "rows": 3, "columns": 4, "row_height": 4.0,
                 "column_width": 10.0, "text_height": 1.75},
        "evidence": "the C++ engine's m08h_handlers.inc "
                    "(write.entity.table: layer/text/position/rows/columns/"
                    "row_height/column_width/text_height keys)",
    },
    "write.entity.tolerance": {
        "args": {"layer": _F1_LAYER, "text": "%%v|A|B",
                 "location": {"x": 8.0, "y": 1.0, "z": 0.0},
                 "normal": {"x": 0.0, "y": 0.0, "z": 1.0},
                 "direction": {"x": 1.0, "y": 1.0, "z": 0.0}},
        "evidence": "the C++ engine's m08g_handlers.inc "
                    "(write.entity.tolerance: layer/text/location/normal/direction keys)",
    },
    "write.entity.trace": {
        "args": {"layer": _F1_LAYER,
                 "p0": {"x": 1.0, "y": 2.0, "z": 0.0},
                 "p1": {"x": 3.0, "y": 0.0, "z": 0.0},
                 "p2": {"x": 3.5, "y": 2.5, "z": 0.0},
                 "p3": {"x": -0.5, "y": 2.0, "z": 0.0}},
        "evidence": "the C++ engine's m08g_handlers.inc "
                    "(write.entity.trace: layer/p0/p1/p2/p3 keys)",
    },
    "write.entity.xline": {
        "args": {"layer": _F1_LAYER, "base": {"x": 1.0, "y": 2.0, "z": 0.0},
                 "direction": {"x": 1.0, "y": 1.0, "z": 0.0}},
        "evidence": "the C++ engine's m08g_handlers.inc "
                    "(write.entity.xline: layer/base/direction keys)",
    },
    "write.linetype.create": {
        "args": {"name": "AUTOCAD_MCP_F1_PROBE_LINETYPE",
                 "description": "F1 probe linetype",
                 "dash_lengths": [0.5, -0.25, 0.0]},
        "evidence": "the C++ engine's NativeJob.cpp "
                    "(write.linetype.create: name/description/dash_lengths keys)",
    },
    "write.textstyle.create": {
        "args": {"name": "AUTOCAD_MCP_F1_PROBE_TEXTSTYLE", "height": 2.5,
                 "width_factor": 0.75, "oblique_angle": 0.1},
        "evidence": "the C++ engine's NativeJob.cpp "
                    "(write.textstyle.create: name/height/width_factor/oblique_angle keys)",
    },
    "write.ucs.create": {
        "args": {"name": "AUTOCAD_MCP_F1_PROBE_UCS",
                 "origin": {"x": 2.0, "y": 3.0, "z": 0.0},
                 "x_axis": {"x": 0.0, "y": 1.0, "z": 0.0},
                 "y_axis": {"x": -1.0, "y": 0.0, "z": 0.0}},
        "evidence": "the C++ engine's NativeJob.cpp "
                    "(write.ucs.create: name/origin/x_axis/y_axis keys)",
    },
    "write.view.create": {
        "args": {"name": "AUTOCAD_MCP_F1_PROBE_VIEW",
                 "center": {"x": 12.0, "y": 7.0},
                 "height": 20.0, "width": 30.0,
                 "target": {"x": 0.0, "y": 0.0, "z": 0.0},
                 "view_direction": {"x": 1.0, "y": 1.0, "z": 1.0},
                 "twist": 0.2, "lens_length": 60.0,
                 "perspective_enabled": 1},
        "evidence": "the C++ engine's NativeJob.cpp "
                    "(write.view.create: name/center/height/width/target/"
                    "view_direction/twist/lens_length/perspective_enabled keys)",
    },
    "write.vport.create": {
        "args": {"name": "AUTOCAD_MCP_F1_PROBE_VPORT",
                 "lower_left": {"x": 0.0, "y": 0.0},
                 "upper_right": {"x": 1.5, "y": 1.0},
                 "center": {"x": 10.0, "y": 5.0},
                 "height": 20.0, "width": 30.0,
                 "target": {"x": 0.0, "y": 0.0, "z": 0.0},
                 "view_direction": {"x": 0.0, "y": 0.0, "z": 1.0},
                 "circle_sides": 24, "grid_enabled": 1,
                 "snap_enabled": 1, "snap_angle": 0.2,
                 "ucs_per_viewport": 1},
        "evidence": "the C++ engine's NativeJob.cpp "
                    "(write.vport.create: name/lower_left/upper_right/center/"
                    "height/width/target/view_direction/circle_sides/grid_enabled/"
                    "snap_enabled/snap_angle/ucs_per_viewport keys)",
    },
}


_REACHABLE_FIXTURE_DIR = LAB / "measure" / "reachable_fixtures"


def _merge_reachable_fixtures() -> int:
    if not _REACHABLE_FIXTURE_DIR.is_dir():
        return 0
    merged = 0
    for frag in sorted(_REACHABLE_FIXTURE_DIR.glob("*.json")):
        try:
            data = json.loads(frag.read_text(encoding="utf-8"))
        except (OSError, ValueError):
            continue
        entries = data.get("fixtures", data) if isinstance(data, dict) else {}
        if not isinstance(entries, dict):
            continue
        frag_dwg = data.get("dwg") if isinstance(data, dict) else None
        for op_id, entry in entries.items():
            if op_id in FIXTURES:
                continue
            if isinstance(entry, dict) and isinstance(entry.get("args"), dict):
                FIXTURES[op_id] = {
                    "args": entry["args"],
                    "evidence": entry.get("evidence", ""),
                    "source_fragment": frag.name,
                }
                if isinstance(frag_dwg, str) and frag_dwg:
                    FIXTURES[op_id]["dwg"] = frag_dwg
                merged += 1
    return merged


_MERGED_REACHABLE_FIXTURES = _merge_reachable_fixtures()


def runtime_available() -> tuple[bool, str]:
    try:
        autocad = cadctl.Cad().status().get("autocad") or {}
    except FileNotFoundError as exc:
        return False, str(exc)
    if not autocad.get("found"):
        return False, autocad.get("reason") or "AutoCAD not found"
    if not DEFAULT_DWG.exists():
        return False, f"no fixture DWG at {DEFAULT_DWG}"
    return True, autocad["console"]


def classify_probe_response(env: dict, *, is_empty_arg: bool) -> str:
    if not isinstance(env, dict):
        raise ValueError("classify_probe_response requires a probe envelope dict")

    if env.get("_probe_crash"):
        return CRASH
    if env.get("_probe_timeout"):
        return ATTENDED_ONLY

    executed = env.get("executed", True)
    status = env.get("status")

    if env.get("error_code") == "TIMEOUT":
        return ATTENDED_ONLY
    if env.get("error_code") == "CONSOLE_DIED":
        return CRASH
    if env.get("error_code") in ENGINE_UNAVAILABLE:
        raise RuntimeAvailabilityError(env.get("reason") or env["error_code"])

    if not executed:
        if status == "not_found":
            return OPERATION_NOT_IMPLEMENTED
        return BLOCKED_BY_POLICY

    try:
        receipt = parse_execution_receipt(env)
        if receipt is None:
            raise ExecutionReceiptError(
                "MISSING_EXECUTION_RECEIPT",
                "executed operation has no execution receipt",
            )
        if not receipt.provenance_verified:
            return CRASH
    except ExecutionReceiptError:
        return CRASH

    result = env.get("result")
    result = result if isinstance(result, dict) else {}

    if status in ("blocked", "not_implemented"):
        return OPERATION_NOT_IMPLEMENTED

    if status == "error":
        code = str(env.get("error_code") or result.get("error_code") or "").upper()
        if not code:
            return CRASH
        if code in ("OPERATION_NOT_IMPLEMENTED", "OPERATION_DISPATCH_MISMATCH"):
            return OPERATION_NOT_IMPLEMENTED
        if code == "ORIGINAL_WRITE_FORBIDDEN":
            return BLOCKED_BY_POLICY
        return REACHABLE

    if result.get("created") is True:
        return RUNNABLE_BUT_DEGENERATE if is_empty_arg else RUNNABLE
    return RUNNABLE


def _probe_field_summary(env: dict, cls: str) -> dict:
    result = env.get("result") if isinstance(env.get("result"), dict) else {}
    return {
        "attempted": True,
        "class": cls,
        "status": env.get("status"),
        "created": result.get("created"),
        "error_code": env.get("error_code") or result.get("error_code"),
        "reason": env.get("reason") or result.get("error"),
    }


def classify_op_result(payload: dict) -> dict:
    if payload.get("_original_mutated"):
        raise OriginalMutatedError(payload.get("error") or "original DWG mutated mid-probe")

    if payload.get("_probe_crash"):
        empty_summary = {"attempted": True, "class": CRASH, "status": None, "created": None,
                          "error_code": None,
                          "reason": payload.get("reason") or "isolated probe worker crashed"}
        return {"class": CRASH, "empty_arg_probe": empty_summary, "valid_arg_probe": None,
                "input_validated": None}
    if payload.get("_probe_timeout"):
        empty_summary = {"attempted": True, "class": ATTENDED_ONLY, "status": None, "created": None,
                          "error_code": None,
                          "reason": f"probe exceeded {payload.get('timeout_sec')}s (no headless UI to answer it)"}
        return {"class": ATTENDED_ONLY, "empty_arg_probe": empty_summary, "valid_arg_probe": None,
                "input_validated": None}

    empty_env = payload.get("empty_env") or {}
    empty_class = classify_probe_response(empty_env, is_empty_arg=True)
    empty_summary = _probe_field_summary(empty_env, empty_class)

    valid_env = payload.get("valid_env")
    valid_class = None
    valid_summary = None
    if valid_env is not None:
        valid_class = classify_probe_response(valid_env, is_empty_arg=False)
        valid_summary = _probe_field_summary(valid_env, valid_class)

    if empty_class == CRASH or valid_class == CRASH:
        overall = CRASH
    elif empty_class == ATTENDED_ONLY or valid_class == ATTENDED_ONLY:
        overall = ATTENDED_ONLY
    elif valid_class == RUNNABLE:
        overall = RUNNABLE
    elif empty_class == RUNNABLE_BUT_DEGENERATE:
        overall = RUNNABLE_BUT_DEGENERATE
    elif valid_class is not None:
        overall = valid_class
    else:
        overall = empty_class

    input_validated = None if overall in (CRASH, ATTENDED_ONLY) else empty_class != RUNNABLE_BUT_DEGENERATE

    return {
        "class": overall,
        "empty_arg_probe": empty_summary,
        "valid_arg_probe": valid_summary,
        "input_validated": input_validated,
    }


def _check_original_unchanged(op_id: str, probe_label: str, env: dict) -> None:
    try:
        receipt = parse_execution_receipt(env)
    except ExecutionReceiptError:
        return
    if receipt is not None and "ORIGINAL_CHANGED" in receipt.failure_codes:
        raise OriginalMutatedError(
            f"{op_id} ({probe_label} probe): original DWG sha changed mid-run -- {env.get('reason')!r}"
        )


def _run_probe_call(cad: cadctl.Cad, op_id: str, dwg_path: Path | str, out_dir: Path | str,
                    *, args: dict, probe_label: str) -> dict:
    out_dir = Path(out_dir)
    out_dir.mkdir(parents=True, exist_ok=True)
    env = cad.run_operation(op_id, args=args, dwg_path=str(dwg_path), out_dir=str(out_dir))
    _check_original_unchanged(op_id, probe_label, env)
    return env


def probe_one(op_id: str, dwg_path: Path | str, out_dir: Path | str, *, fixture: dict | None = None) -> dict:
    cad = cadctl.Cad()
    out_dir = Path(out_dir)

    empty_env = _run_probe_call(cad, op_id, dwg_path, out_dir / "empty",
                                args={}, probe_label="empty-arg")

    valid_env = None
    if fixture is not None:
        valid_env = _run_probe_call(cad, op_id, dwg_path, out_dir / "valid",
                                    args=fixture, probe_label="valid-arg")

    return {"op_id": op_id, "empty_env": empty_env, "valid_env": valid_env}


def _write_json_atomic(path: Path, obj: dict) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    with open(path, "w", encoding="utf-8", newline="\n") as fh:
        json.dump(obj, fh, ensure_ascii=False)
        fh.flush()
        os.fsync(fh.fileno())


def _worker_main(op_id: str, dwg_path: str, out_dir: str, fixture_json: str | None) -> int:
    fixture = json.loads(fixture_json) if fixture_json else None
    out_dir_p = Path(out_dir)
    result_path = out_dir_p / "probe_result.json"
    probe_label = "valid-arg" if fixture is not None else "empty-arg"
    try:
        payload = _run_probe_call(cadctl.Cad(), op_id, dwg_path, out_dir_p,
                                  args=fixture or {}, probe_label=probe_label)
    except OriginalMutatedError as exc:
        _write_json_atomic(result_path, {"op_id": op_id, "_original_mutated": True, "error": str(exc)})
        return EXIT_ORIGINAL_MUTATED
    _write_json_atomic(result_path, payload)
    return EXIT_OK


def _spawn_worker(cmd: list[str], *, cwd: str, timeout_sec: float, result_path: Path) -> dict:
    result_path = Path(result_path)
    try:
        proc = subprocess.run(cmd, cwd=cwd, capture_output=True, text=True,
                               encoding="utf-8", errors="replace", timeout=timeout_sec)
    except subprocess.TimeoutExpired:
        return {"_probe_timeout": True, "timeout_sec": timeout_sec}

    if proc.returncode == EXIT_ORIGINAL_MUTATED:
        if result_path.exists():
            try:
                payload = json.loads(result_path.read_text(encoding="utf-8"))
            except (ValueError, OSError):
                payload = {}
            payload["_original_mutated"] = True
            return payload
        return {"_original_mutated": True, "reason": "worker exited ORIGINAL_MUTATED with no result file"}

    if proc.returncode != EXIT_OK:
        return {"_probe_crash": True, "exit_code": proc.returncode,
                "stderr_tail": (proc.stderr or "")[-2000:]}

    if not result_path.exists():
        return {"_probe_crash": True, "reason": "worker exited 0 but wrote no result file",
                "stderr_tail": (proc.stderr or "")[-2000:]}
    try:
        return json.loads(result_path.read_text(encoding="utf-8"))
    except (ValueError, OSError) as exc:
        return {"_probe_crash": True, "reason": f"result file unreadable: {exc}"}


def _run_probe_leg(op_id: str, dwg_path: Path | str, out_dir: Path | str, *,
                   fixture: dict | None, timeout_sec: float) -> tuple[dict, float]:
    out_dir = Path(out_dir)
    cmd = [sys.executable, str(_THIS_FILE), "--probe-one", op_id,
           "--dwg", str(dwg_path), "--out-dir", str(out_dir)]
    if fixture is not None:
        cmd += ["--fixture-json", json.dumps(fixture, ensure_ascii=False)]
    started = time.monotonic()
    payload = _spawn_worker(cmd, cwd=str(ROUTER_HOME), timeout_sec=timeout_sec,
                            result_path=out_dir / "probe_result.json")
    return payload, (time.monotonic() - started)


def _leg_timeout_reason(probe_label: str, timeout_sec: float,
                        completed_legs: list[tuple[str, float]] | None = None) -> str:
    completed_legs = completed_legs or []
    reason = f"{probe_label} leg exceeded {timeout_sec:.1f}s"
    if not completed_legs:
        return f"{reason} (no headless UI to answer it)"
    details = "; ".join(f"{label} leg completed in {elapsed:.1f}s" for label, elapsed in completed_legs)
    return f"{reason} ({details})"


def _run_isolated(op_id: str, dwg_path: Path | str, out_dir: Path | str,
                   fixture: dict | None, timeout_sec: float) -> dict:
    out_dir = Path(out_dir)
    empty_env, empty_elapsed = _run_probe_leg(op_id, dwg_path, out_dir / "empty",
                                              fixture=None, timeout_sec=timeout_sec)
    if empty_env.get("_original_mutated"):
        return empty_env
    if empty_env.get("_probe_timeout"):
        return {
            "op_id": op_id,
            "empty_env": {
                "_probe_timeout": True,
                "timeout_sec": timeout_sec,
                "reason": _leg_timeout_reason("empty-arg", timeout_sec),
            },
            "valid_env": None,
        }
    if empty_env.get("_probe_crash") or fixture is None:
        return {"op_id": op_id, "empty_env": empty_env, "valid_env": None}

    valid_env, _ = _run_probe_leg(op_id, dwg_path, out_dir / "valid",
                                  fixture=fixture, timeout_sec=timeout_sec)
    if valid_env.get("_original_mutated"):
        return valid_env
    if valid_env.get("_probe_timeout"):
        valid_env = {
            "_probe_timeout": True,
            "timeout_sec": timeout_sec,
            "reason": _leg_timeout_reason("valid-arg", timeout_sec,
                                           [("empty-arg", empty_elapsed)]),
        }
    return {"op_id": op_id, "empty_env": empty_env, "valid_env": valid_env}


def _now_iso() -> str:
    return datetime.now(timezone.utc).isoformat()


def _ts() -> str:
    return datetime.now().strftime("%Y%m%d_%H%M%S_%f")[:-3]


def _safe_name(op_id: str) -> str:
    return op_id.replace(".", "_").replace(":", "_")


def build_row(op: dict, *, live_payload: dict | None = None) -> dict:
    op_id = op.get("id") or op.get("operation")
    row = {
        "schema": MATRIX_SCHEMA,
        "op_id": op_id,
        "family": op.get("family"),
        "registry_status": op.get("status"),
        "fixture_available": op_id in FIXTURES,
        "fixture_evidence": FIXTURES.get(op_id, {}).get("evidence"),
        "gating_v2_a4": op_id in V2_A4_REQUIRED_OPS,
    }

    static_class = policy_preclassify(op)
    if static_class is not None:
        row.update({
            "class": static_class,
            "classification_source": "policy_static",
            "empty_arg_probe": None,
            "valid_arg_probe": None,
            "input_validated": None,
            "probed_at": None,
            "notes": _policy_note(op, static_class),
        })
        return row

    if live_payload is None:
        row.update({
            "class": None,
            "classification_source": "pending",
            "empty_arg_probe": None,
            "valid_arg_probe": None,
            "input_validated": None,
            "probed_at": None,
            "notes": "live probe deferred (DONE_NEEDS_RUNTIME) -- "
                     "see the F1 build report for the exact deferred command",
        })
        return row

    agg = classify_op_result(live_payload)
    row.update(agg)
    row["classification_source"] = "live_probe"
    row["probed_at"] = _now_iso()
    row["notes"] = ""
    return row


def write_jsonl(rows: list[dict], out_path: Path | str) -> None:
    out_path = Path(out_path)
    out_path.parent.mkdir(parents=True, exist_ok=True)
    tmp = out_path.with_name(out_path.name + ".tmp")
    with open(tmp, "w", encoding="utf-8", newline="\n") as fh:
        for row in rows:
            fh.write(json.dumps(row, ensure_ascii=False))
            fh.write("\n")
        fh.flush()
        os.fsync(fh.fileno())
    for _attempt in range(10):
        try:
            tmp.replace(out_path)
            return
        except PermissionError:
            time.sleep(0.1 * (_attempt + 1))
    tmp.replace(out_path)


def run_plan(registry_path: Path | str = OPERATIONS, out_path: Path | str = DEFAULT_OUT) -> list[dict]:
    ops = load_operations(registry_path)
    rows = [build_row(op) for op in ops]
    write_jsonl(rows, out_path)
    return rows


def run_live(registry_path: Path | str = OPERATIONS, dwg_path: Path | str = DEFAULT_DWG,
             out_path: Path | str = DEFAULT_OUT, ops_subset: list[str] | None = None,
             timeout_sec: float = DEFAULT_TIMEOUT_SEC, work_dir: Path | str | None = None) -> list[dict]:
    ok, detail = runtime_available()
    if not ok:
        raise RuntimeAvailabilityError(f"--live requested but the CAD runtime is unavailable: {detail}")

    ops = load_operations(registry_path)
    wanted = set(ops_subset) if ops_subset else None
    work_dir = Path(work_dir) if work_dir else ROUTER_HOME / "runs" / "probe_reachability" / _ts()

    rows: list[dict] = []
    for op in ops:
        op_id = op.get("id") or op.get("operation")
        static_class = policy_preclassify(op)
        if static_class is not None:
            rows.append(build_row(op))
        elif wanted is not None and op_id not in wanted:
            rows.append(build_row(op))
        else:
            fx = FIXTURES.get(op_id, {})
            fixture = fx.get("args")
            op_dwg = dwg_path
            if fx.get("dwg"):
                cand = ROUTER_HOME / fx["dwg"]
                if cand.is_file():
                    op_dwg = cand
            op_dir = work_dir / _safe_name(op_id)
            payload = _run_isolated(op_id, op_dwg, op_dir, fixture, timeout_sec)
            if payload.get("_original_mutated"):
                write_jsonl(rows + [build_row(op)], out_path)
                raise OriginalMutatedError(f"{op_id}: {payload}")
            rows.append(build_row(op, live_payload=payload))
        write_jsonl(rows, out_path)

    return rows


def _build_arg_parser() -> argparse.ArgumentParser:
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--registry", default=str(OPERATIONS), help="path to config/operations.json")
    ap.add_argument("--dwg", default=str(DEFAULT_DWG), help="fixture DWG to stage from (never mutated)")
    ap.add_argument("--out", default=str(DEFAULT_OUT), help="output lab/measure/reachable_matrix.jsonl path")
    ap.add_argument("--live", action="store_true",
                     help="actually call cad_run_operation; default is a static --plan (no CAD runtime touched)")
    ap.add_argument("--ops", default=None,
                     help="comma-separated op_id subset for --live (omit = full sweep of every implemented op)")
    ap.add_argument("--timeout-sec", type=float, default=DEFAULT_TIMEOUT_SEC,
                     help="per-probe-leg isolated-subprocess timeout (empty-arg and valid-arg each get the full budget; a true hang still = ATTENDED_ONLY)")
    ap.add_argument("--work-dir", default=None, help="scratch dir for staged copies (default: runs/probe_reachability/<ts>)")
    ap.add_argument("--check-runtime", action="store_true", help="report whether a --live sweep is even possible here, then exit")
    ap.add_argument("--probe-one", dest="probe_one_op", default=None, help=argparse.SUPPRESS)
    ap.add_argument("--fixture-json", dest="fixture_json", default=None, help=argparse.SUPPRESS)
    ap.add_argument("--out-dir", dest="out_dir", default=None, help=argparse.SUPPRESS)
    return ap


def main(argv: list[str] | None = None) -> int:
    args = _build_arg_parser().parse_args(argv)

    if args.probe_one_op:
        return _worker_main(args.probe_one_op, args.dwg, args.out_dir, args.fixture_json)

    if args.check_runtime:
        ok, detail = runtime_available()
        print(json.dumps({"available": ok, "detail": detail}, indent=1))
        return 0 if ok else 1

    try:
        if args.live:
            ops_subset = [o.strip() for o in args.ops.split(",") if o.strip()] if args.ops else None
            rows = run_live(args.registry, args.dwg, args.out, ops_subset, args.timeout_sec, args.work_dir)
        else:
            rows = run_plan(args.registry, args.out)
    except (OriginalMutatedError, RuntimeAvailabilityError) as exc:
        print(f"ABORTED: {type(exc).__name__}: {exc}", file=sys.stderr)
        return 2

    by_class: dict[str | None, int] = {}
    by_source: dict[str, int] = {}
    for row in rows:
        by_class[row["class"]] = by_class.get(row["class"], 0) + 1
        by_source[row["classification_source"]] = by_source.get(row["classification_source"], 0) + 1
    print(json.dumps({
        "schema": MATRIX_SCHEMA,
        "total_rows": len(rows),
        "by_class": by_class,
        "by_classification_source": by_source,
        "out": str(args.out),
    }, indent=1, ensure_ascii=False))
    return 0


if __name__ == "__main__":
    sys.exit(main())
