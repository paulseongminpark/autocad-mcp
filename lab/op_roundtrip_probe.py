#!/usr/bin/env python3
from __future__ import annotations

import json
import math
import os
import sys
from typing import Any, Callable, Dict, List, Optional

from places import ROOT
_ROUTER_HOME = str(ROOT)

from xdata_blocks import rows_of

SCHEMA_ID = "autocad_mcp.op_roundtrip_probe.v1"
IR_SCHEMA_ID = "autocad_mcp.dwg_graph_ir.v1"
_JSON_ENCODING = "utf-8-sig"


def _import_optional(module_name: str):
    try:
        return __import__(module_name)
    except Exception:
        return None


def load_ir(path) -> Dict[str, Any]:
    with open(path, "r", encoding=_JSON_ENCODING) as fh:
        return json.load(fh)


def _load_ir_maybe(value: Any) -> Dict[str, Any]:
    if isinstance(value, dict):
        return value
    return load_ir(value)


def _find_by_name_casefold(records: Optional[List[Any]],
                            name: str) -> Optional[Dict[str, Any]]:
    target = name.casefold()
    for rec in (records or []):
        if isinstance(rec, dict):
            rec_name = rec.get("name")
            if isinstance(rec_name, str) and rec_name.casefold() == target:
                return rec
    return None


def resolve_native_op(op_name: str, *, patch_ops_mod=None) -> Optional[str]:
    mod = patch_ops_mod if patch_ops_mod is not None else _import_optional("patch_ops")
    if mod is None:
        return None
    return (getattr(mod, "NATIVE_WRITE_OP_MAP", None) or {}).get(op_name)


def _point_to_list(coords: Any) -> list:
    if isinstance(coords, dict):
        return [coords.get("x", 0.0), coords.get("y", 0.0), coords.get("z", 0.0)]
    return list(coords)


def _expect_create_line(args: Dict[str, Any]) -> Dict[str, Any]:
    return {
        "dxf_name": "LINE", "layer": args.get("layer") or "0",
        "geometry": {"kind": "line", "start": _point_to_list(args["start"]),
                    "end": _point_to_list(args["end"])},
    }


def _expect_create_circle(args: Dict[str, Any]) -> Dict[str, Any]:
    return {
        "dxf_name": "CIRCLE", "layer": args.get("layer") or "0",
        "geometry": {"kind": "circle", "center": _point_to_list(args["center"]),
                    "radius": args["radius"]},
    }


def _expect_create_arc(args: Dict[str, Any]) -> Dict[str, Any]:
    return {
        "dxf_name": "ARC", "layer": args.get("layer") or "0",
        "geometry": {"kind": "arc", "center": _point_to_list(args["center"]),
                    "radius": args["radius"], "start_angle": args["start_angle"],
                    "end_angle": args["end_angle"]},
    }


def _expect_create_text(args: Dict[str, Any]) -> Dict[str, Any]:
    return {
        "dxf_name": "TEXT", "layer": args.get("layer") or "0",
        "geometry": {"kind": "text", "position": _point_to_list(args["position"]),
                    "text": args.get("text", ""), "height": args["height"]},
    }


def _expect_create_mtext(args: Dict[str, Any]) -> Dict[str, Any]:
    return {
        "dxf_name": "MTEXT", "layer": args.get("layer") or "0",
        "geometry": {"kind": "mtext", "position": _point_to_list(args["position"]),
                    "text": args.get("text", ""), "height": args["height"]},
    }


def _expect_create_polyline(args: Dict[str, Any]) -> Dict[str, Any]:
    vertices = [{"point": [pt.get("x", 0.0), pt.get("y", 0.0), 0.0],
                "bulge": pt.get("bulge", 0.0)}
                for pt in (args.get("points") or [])]
    closed = bool(args.get("closed", 0))
    return {
        "dxf_name": "LWPOLYLINE", "layer": args.get("layer") or "0",
        "geometry": {"kind": "lwpolyline", "vertices": vertices, "closed": closed},
    }


def _expect_create_polyline2d(args: Dict[str, Any]) -> Dict[str, Any]:
    vertices = [{"point": [pt.get("x", 0.0), pt.get("y", 0.0), 0.0],
                "bulge": pt.get("bulge", 0.0)}
                for pt in (args.get("points") or [])]
    closed = bool(args.get("closed", 0))
    return {
        "dxf_name": "LWPOLYLINE", "layer": args.get("layer") or "0",
        "geometry": {"kind": "lwpolyline", "vertices": vertices, "closed": closed},
    }


def _expect_create_polyline2d_deep(args: Dict[str, Any]) -> Dict[str, Any]:
    elevation = args.get("elevation", 0.0)
    vertices = [{"point": [pt.get("x", 0.0), pt.get("y", 0.0), elevation],
                "bulge": pt.get("bulge", 0.0),
                "start_width": pt.get("start_width", 0.0),
                "end_width": pt.get("end_width", 0.0)}
                for pt in (args.get("points") or [])]
    closed = bool(args.get("closed", 0))
    return {
        "dxf_name": "POLYLINE", "layer": args.get("layer") or "0",
        "geometry": {
            "kind": "polyline", "vertices": vertices, "closed": closed,
            "elevation": elevation,
            "default_start_width": args.get("default_start_width", 0.0),
            "default_end_width": args.get("default_end_width", 0.0),
        },
    }


def _expect_create_polyline3d(args: Dict[str, Any]) -> Dict[str, Any]:
    vertices = [{"point": _point_to_list(p)} for p in (args.get("points") or [])]
    return {
        "dxf_name": "POLYLINE", "layer": args.get("layer") or "0",
        "geometry": {"kind": "polyline", "vertices": vertices, "closed": False},
    }


def _expect_create_polygonmesh(args: Dict[str, Any]) -> Dict[str, Any]:
    vertices = [{"point": _point_to_list(p)} for p in (args.get("points") or [])]
    return {
        "dxf_name": "POLYLINE", "layer": args.get("layer") or "0",
        "geometry": {
            "kind": "polygon_mesh",
            "m_size": args["m_size"], "n_size": args["n_size"],
            "m_closed": False, "n_closed": False,
            "vertices": vertices,
        },
    }


def _expect_create_polyfacemesh(args: Dict[str, Any]) -> Dict[str, Any]:
    raw_points = args.get("points") or args.get("vertices") or []
    vertices = [{"point": _point_to_list(p)} for p in raw_points]
    n = len(vertices)
    face = [1, 2, 3, 4 if n >= 4 else 3]
    return {
        "dxf_name": "POLYLINE", "layer": args.get("layer") or "0",
        "geometry": {
            "kind": "poly_face_mesh",
            "vertices": vertices,
            "faces": [face],
        },
    }


def _expect_create_ellipse(args: Dict[str, Any]) -> Dict[str, Any]:
    return {
        "dxf_name": "ELLIPSE", "layer": args.get("layer") or "0",
        "geometry": {"kind": "ellipse", "center": _point_to_list(args["center"]),
                    "normal": _point_to_list(args["normal"]),
                    "major_axis": _point_to_list(args["major_axis"]),
                    "radius_ratio": args["radius_ratio"],
                    "start_angle": args["start_angle"], "end_angle": args["end_angle"]},
    }


def _expect_create_face3d(args: Dict[str, Any]) -> Dict[str, Any]:
    return {
        "dxf_name": "3DFACE", "layer": args.get("layer") or "0",
        "geometry": {"kind": "face3d",
                    "p0": _point_to_list(args["p0"]), "p1": _point_to_list(args["p1"]),
                    "p2": _point_to_list(args["p2"]), "p3": _point_to_list(args["p3"]),
                    "edge_visibility": [True, True, True, True]},
    }


def _expect_create_solid2d(args: Dict[str, Any]) -> Dict[str, Any]:
    return {
        "dxf_name": "SOLID", "layer": args.get("layer") or "0",
        "geometry": {"kind": "solid",
                    "p0": _point_to_list(args["p0"]), "p1": _point_to_list(args["p1"]),
                    "p2": _point_to_list(args["p2"]), "p3": _point_to_list(args["p3"])},
    }


def _expect_create_trace(args: Dict[str, Any]) -> Dict[str, Any]:
    return {
        "dxf_name": "TRACE", "layer": args.get("layer") or "0",
        "geometry": {"kind": "trace",
                    "p0": _point_to_list(args["p0"]), "p1": _point_to_list(args["p1"]),
                    "p2": _point_to_list(args["p2"]), "p3": _point_to_list(args["p3"])},
    }


def _rotated_dimension_measurement(p1: list, p2: list, rotation: float) -> float:
    dx = p2[0] - p1[0]
    dy = p2[1] - p1[1]
    return abs(dx * math.cos(rotation) + dy * math.sin(rotation))


def _rotated_dimension_line_point(p1: list, p2: list, rotation: float, dim_line_arg: list) -> list:
    ux, uy = math.cos(rotation), math.sin(rotation)
    vx, vy = -uy, ux
    dx = dim_line_arg[0] - p1[0]
    dy = dim_line_arg[1] - p1[1]
    offset = dx * vx + dy * vy
    return [p2[0] + offset * vx, p2[1] + offset * vy, p2[2]]


def _expect_create_dimension(args: Dict[str, Any]) -> Dict[str, Any]:
    xline1 = _point_to_list(args["xline1"])
    xline2 = _point_to_list(args["xline2"])
    rotation = args["rotation"]
    dim_line_arg = _point_to_list(args["dim_line"])
    return {
        "dxf_name": "DIMENSION", "layer": args.get("layer") or "0",
        "geometry": {
            "kind": "dimension",
            "xline1_point": xline1, "xline2_point": xline2,
            "dim_line_point": _rotated_dimension_line_point(xline1, xline2, rotation, dim_line_arg),
            "rotation": rotation,
            "measurement": _rotated_dimension_measurement(xline1, xline2, rotation),
        },
    }


def _expect_create_dimension_aligned(args: Dict[str, Any]) -> Dict[str, Any]:
    xline1 = _point_to_list(args["xline1"])
    xline2 = _point_to_list(args["xline2"])
    baseline_rotation = math.atan2(xline2[1] - xline1[1], xline2[0] - xline1[0])
    dim_line_arg = _point_to_list(args["dim_line"])
    return {
        "dxf_name": "DIMENSION", "layer": args.get("layer") or "0",
        "geometry": {
            "kind": "dimension",
            "xline1_point": xline1, "xline2_point": xline2,
            "dim_line_point": _rotated_dimension_line_point(
                xline1, xline2, baseline_rotation, dim_line_arg),
            "measurement": _rotated_dimension_measurement(xline1, xline2, baseline_rotation),
        },
    }


def _expect_create_dimension_radial(args: Dict[str, Any]) -> Dict[str, Any]:
    center = _point_to_list(args["center"])
    chord = _point_to_list(args["chord_point"])
    dx, dy, dz = chord[0] - center[0], chord[1] - center[1], chord[2] - center[2]
    measurement = math.sqrt(dx * dx + dy * dy + dz * dz)
    return {
        "dxf_name": "DIMENSION", "layer": args.get("layer") or "0",
        "geometry": {
            "kind": "dimension",
            "center": center, "chord_point": chord,
            "measurement": measurement,
        },
    }


def _expect_create_dimension_diametric(args: Dict[str, Any]) -> Dict[str, Any]:
    chord = _point_to_list(args["chord_point"])
    far_chord = _point_to_list(args["far_chord_point"])
    dx, dy, dz = far_chord[0] - chord[0], far_chord[1] - chord[1], far_chord[2] - chord[2]
    measurement = math.sqrt(dx * dx + dy * dy + dz * dz)
    return {
        "dxf_name": "DIMENSION", "layer": args.get("layer") or "0",
        "geometry": {
            "kind": "dimension",
            "chord_point": chord, "far_chord_point": far_chord,
            "measurement": measurement,
        },
    }


def _expect_create_dimension_radiallarge(args: Dict[str, Any]) -> Dict[str, Any]:
    center = _point_to_list(args["center"])
    chord = _point_to_list(args["chord_point"])
    override_center = _point_to_list(args["override_center"])
    jog_point = _point_to_list(args["jog_point"])
    jog_angle = args.get("jog_angle", 0.785398163397448)
    dx, dy, dz = chord[0] - center[0], chord[1] - center[1], chord[2] - center[2]
    measurement = math.sqrt(dx * dx + dy * dy + dz * dz)
    return {
        "dxf_name": "DIMENSION", "layer": args.get("layer") or "0",
        "geometry": {
            "kind": "dimension",
            "center": center, "chord_point": chord,
            "override_center": override_center, "jog_point": jog_point,
            "jog_angle": jog_angle,
            "measurement": measurement,
        },
    }


def _expect_create_dimension_ordinate(args: Dict[str, Any]) -> Dict[str, Any]:
    defining_point = _point_to_list(args["defining_point"])
    leader_end_point = _point_to_list(args["leader_end_point"])
    use_x_axis = bool(args.get("use_x_axis", True))
    measurement = defining_point[0] if use_x_axis else defining_point[1]
    return {
        "dxf_name": "DIMENSION", "layer": args.get("layer") or "0",
        "geometry": {
            "kind": "dimension",
            "defining_point": defining_point, "leader_end_point": leader_end_point,
            "use_x_axis": use_x_axis, "measurement": measurement,
        },
    }


def _arc_dimension_signed_span(center: list, p1: list, p2: list, arc_point: list):
    radius = math.hypot(p1[0] - center[0], p1[1] - center[1])
    a1 = math.atan2(p1[1] - center[1], p1[0] - center[0])
    a2 = math.atan2(p2[1] - center[1], p2[0] - center[0])
    a_arc = math.atan2(arc_point[1] - center[1], arc_point[0] - center[0])
    span_ccw = (a2 - a1) % (2 * math.pi)
    arc_ccw = (a_arc - a1) % (2 * math.pi)
    signed_span = span_ccw if arc_ccw <= span_ccw else -(2 * math.pi - span_ccw)
    return radius, a1, signed_span


def _arc_dimension_measurement(center: list, p1: list, p2: list, arc_point: list) -> float:
    radius, _a1, signed_span = _arc_dimension_signed_span(center, p1, p2, arc_point)
    return radius * abs(signed_span)


def _arc_dimension_arc_point(center: list, p1: list, p2: list, arc_point: list) -> list:
    radius, a1, signed_span = _arc_dimension_signed_span(center, p1, p2, arc_point)
    third_angle = a1 + signed_span / 3.0
    cz = center[2] if len(center) > 2 else 0.0
    return [center[0] + radius * math.cos(third_angle),
            center[1] + radius * math.sin(third_angle), cz]


def _expect_create_dimension_arc(args: Dict[str, Any]) -> Dict[str, Any]:
    center = _point_to_list(args["center"])
    xline1 = _point_to_list(args["xline1"])
    xline2 = _point_to_list(args["xline2"])
    arc_point_arg = _point_to_list(args["arc_point"])
    return {
        "dxf_name": "DIMENSION", "layer": args.get("layer") or "0",
        "geometry": {
            "kind": "dimension",
            "center": center, "xline1_point": xline1, "xline2_point": xline2,
            "arc_point": _arc_dimension_arc_point(center, xline1, xline2, arc_point_arg),
            "measurement": _arc_dimension_measurement(center, xline1, xline2, arc_point_arg),
        },
    }


def _angular2line_line_intersect(l1s: list, l1e: list, l2s: list, l2e: list):
    x1, y1 = l1s[0], l1s[1]; x2, y2 = l1e[0], l1e[1]
    x3, y3 = l2s[0], l2s[1]; x4, y4 = l2e[0], l2e[1]
    d = (x1 - x2) * (y3 - y4) - (y1 - y2) * (x3 - x4)
    px = ((x1 * y2 - y1 * x2) * (x3 - x4) - (x1 - x2) * (x3 * y4 - y3 * x4)) / d
    py = ((x1 * y2 - y1 * x2) * (y3 - y4) - (y1 - y2) * (x3 * y4 - y3 * x4)) / d
    return [px, py]


def _angular2line_sector(l1s: list, l1e: list, l2s: list, l2e: list, arc_point: list):
    apex = _angular2line_line_intersect(l1s, l1e, l2s, l2e)
    a1 = math.atan2(l1e[1] - l1s[1], l1e[0] - l1s[0]) % (2 * math.pi)
    a2 = math.atan2(l2e[1] - l2s[1], l2e[0] - l2s[0]) % (2 * math.pi)
    bounds = sorted([a1, a2, (a1 + math.pi) % (2 * math.pi), (a2 + math.pi) % (2 * math.pi)])
    unwrapped = [bounds[0]] + [b + (2 * math.pi if b < bounds[0] else 0.0) for b in bounds[1:]]
    unwrapped.append(bounds[0] + 2 * math.pi)
    a_in = math.atan2(arc_point[1] - apex[1], arc_point[0] - apex[0]) % (2 * math.pi)
    a_in_unwrapped = a_in + (2 * math.pi if a_in < unwrapped[0] else 0.0)
    for i in range(4):
        if unwrapped[i] <= a_in_unwrapped <= unwrapped[i + 1]:
            return apex, unwrapped[i], unwrapped[i + 1] - unwrapped[i]
    raise ValueError("arc_point angle did not resolve to any of the 4 sectors")


def _angular2line_measurement(l1s: list, l1e: list, l2s: list, l2e: list, arc_point: list) -> float:
    _apex, _start, span = _angular2line_sector(l1s, l1e, l2s, l2e, arc_point)
    return span


def _angular2line_arc_point(l1s: list, l1e: list, l2s: list, l2e: list, arc_point: list) -> list:
    apex, start, span = _angular2line_sector(l1s, l1e, l2s, l2e, arc_point)
    third_angle = start + span / 3.0
    radius = math.hypot(arc_point[0] - apex[0], arc_point[1] - apex[1])
    az = arc_point[2] if len(arc_point) > 2 else 0.0
    return [apex[0] + radius * math.cos(third_angle), apex[1] + radius * math.sin(third_angle), az]


def _expect_create_dimension_angular2line(args: Dict[str, Any]) -> Dict[str, Any]:
    l1s = _point_to_list(args["xline1_start"])
    l1e = _point_to_list(args["xline1_end"])
    l2s = _point_to_list(args["xline2_start"])
    l2e = _point_to_list(args["xline2_end"])
    arc_point_arg = _point_to_list(args["arc_point"])
    return {
        "dxf_name": "DIMENSION", "layer": args.get("layer") or "0",
        "geometry": {
            "kind": "dimension",
            "xline1_start": l1s, "xline1_end": l1e,
            "xline2_start": l2s, "xline2_end": l2e,
            "arc_point": _angular2line_arc_point(l1s, l1e, l2s, l2e, arc_point_arg),
            "measurement": _angular2line_measurement(l1s, l1e, l2s, l2e, arc_point_arg),
        },
    }


def _angular3pt_measurement(center: list, p1: list, p2: list, arc_point: list) -> float:
    _radius, _a1, signed_span = _arc_dimension_signed_span(center, p1, p2, arc_point)
    return abs(signed_span)


def _angular3pt_arc_point(center: list, p1: list, p2: list, arc_point: list) -> list:
    _radius, a1, signed_span = _arc_dimension_signed_span(center, p1, p2, arc_point)
    third_angle = a1 + signed_span / 3.0
    own_radius = math.hypot(arc_point[0] - center[0], arc_point[1] - center[1])
    cz = center[2] if len(center) > 2 else 0.0
    return [center[0] + own_radius * math.cos(third_angle),
            center[1] + own_radius * math.sin(third_angle), cz]


def _expect_create_dimension_angular3pt(args: Dict[str, Any]) -> Dict[str, Any]:
    center = _point_to_list(args["center"])
    xline1 = _point_to_list(args["xline1"])
    xline2 = _point_to_list(args["xline2"])
    arc_point_arg = _point_to_list(args["arc_point"])
    return {
        "dxf_name": "DIMENSION", "layer": args.get("layer") or "0",
        "geometry": {
            "kind": "dimension",
            "center": center, "xline1_point": xline1, "xline2_point": xline2,
            "arc_point": _angular3pt_arc_point(center, xline1, xline2, arc_point_arg),
            "measurement": _angular3pt_measurement(center, xline1, xline2, arc_point_arg),
        },
    }


def _expect_create_leader(args: Dict[str, Any]) -> Dict[str, Any]:
    vertices_arg = args.get("vertices") or args.get("points") or []
    vertices = [{"point": _point_to_list(p)} for p in vertices_arg]
    return {
        "dxf_name": "LEADER", "layer": args.get("layer") or "0",
        "geometry": {
            "kind": "leader",
            "vertices": vertices, "has_arrow_head": True, "splined": False,
        },
    }


def _expect_create_mleader(args: Dict[str, Any]) -> Dict[str, Any]:
    vertices_arg = args.get("vertices") or args.get("points") or []
    vertices = [{"point": _point_to_list(p)} for p in vertices_arg]
    return {
        "dxf_name": "MULTILEADER", "layer": args.get("layer") or "0",
        "geometry": {
            "kind": "leader",
            "vertices": vertices, "text": args["text"], "height": args["height"],
        },
    }


def _expect_create_spline(args: Dict[str, Any]) -> Dict[str, Any]:
    order = args.get("order", 4)
    if order < 2:
        order = 4
    degree = int(order) - 1
    fit_points = [_point_to_list(p) for p in (args.get("points") or [])]
    return {
        "dxf_name": "SPLINE", "layer": args.get("layer") or "0",
        "geometry": {
            "kind": "spline",
            "degree": degree, "closed": False, "fit_points": fit_points,
        },
    }


def _expect_create_mline(args: Dict[str, Any]) -> Dict[str, Any]:
    points_arg = args.get("points") or []
    if len(points_arg) < 2:
        points_arg = args.get("vertices") or []
    vertices = [{"point": _point_to_list(p)} for p in points_arg]
    closed = bool(args.get("closed", 0))
    return {
        "dxf_name": "MLINE", "layer": args.get("layer") or "0",
        "geometry": {
            "kind": "mline",
            "vertices": vertices, "closed": closed,
            "style": args.get("style") or "Standard",
            "style_scale": float(args.get("scale", 1.0)),
            "justification": args.get("justification", 0),
            "normal": _point_to_list(args.get("normal") or [0.0, 0.0, 1.0]),
            "start_caps": args.get("start_caps", True),
            "end_caps": args.get("end_caps", True),
        },
    }


def _expect_create_blockref(args: Dict[str, Any]) -> Dict[str, Any]:
    scale_arg = args.get("scale")
    scale = _point_to_list(scale_arg) if scale_arg is not None else [1.0, 1.0, 1.0]
    return {
        "dxf_name": "INSERT", "layer": args.get("layer") or "0",
        "geometry": {
            "kind": "block_reference",
            "position": _point_to_list(args["position"]),
            "scale": scale,
            "rotation": args.get("rotation", 0.0),
            "block_name": args["block_name"],
        },
    }


def _expect_append_block_entity(args: Dict[str, Any]) -> Dict[str, Any]:
    entity = args.get("entity") or {}
    kind = entity.get("kind")
    if kind == "line":
        return _expect_create_line(entity)
    if kind == "circle":
        return _expect_create_circle(entity)
    if kind == "arc":
        return _expect_create_arc(entity)
    if kind == "text":
        return _expect_create_text(entity)
    raise NotImplementedError(
        "append_block_entity: no expected-entity builder for entity.kind %r "
        "(wired: line, circle, arc, text)" % kind)


def _expect_create_attribdef(args: Dict[str, Any]) -> Dict[str, Any]:
    return {
        "dxf_name": "ATTDEF", "layer": args.get("layer") or "0",
        "geometry": {
            "kind": "attribute",
            "position": _point_to_list(args.get("position", [0.0, 0.0, 0.0])),
            "text": args.get("text", ""),
            "height": args.get("height", 1.0),
            "tag": args.get("tag", ""),
            "prompt": args.get("prompt", ""),
            "constant": bool(args.get("constant", False)),
            "invisible": bool(args.get("invisible", False)),
            "verifiable": bool(args.get("verifiable", False)),
            "preset": bool(args.get("preset", False)),
        },
    }


def _expect_create_point(args: Dict[str, Any]) -> Dict[str, Any]:
    return {
        "dxf_name": "POINT", "layer": args.get("layer") or "0",
        "geometry": {"kind": "point", "position": _point_to_list(args["position"])},
    }


def _unit_vector(v: list) -> list:
    length = math.sqrt(v[0] ** 2 + v[1] ** 2 + v[2] ** 2)
    if length == 0:
        return [0.0, 0.0, 0.0]
    return [v[0] / length, v[1] / length, v[2] / length]


def _expect_create_ray(args: Dict[str, Any]) -> Dict[str, Any]:
    return {
        "dxf_name": "RAY", "layer": args.get("layer") or "0",
        "geometry": {"kind": "ray", "base_point": _point_to_list(args["base"]),
                    "unit_dir": _unit_vector(_point_to_list(args["direction"]))},
    }


def _expect_create_xline(args: Dict[str, Any]) -> Dict[str, Any]:
    return {
        "dxf_name": "XLINE", "layer": args.get("layer") or "0",
        "geometry": {"kind": "xline", "base_point": _point_to_list(args["base"]),
                    "unit_dir": _unit_vector(_point_to_list(args["direction"]))},
    }


_EXPECTED_ENTITY_BUILDERS: Dict[str, Callable[[Dict[str, Any]], Dict[str, Any]]] = {
    "create_line": _expect_create_line,
    "create_circle": _expect_create_circle,
    "create_arc": _expect_create_arc,
    "create_ellipse": _expect_create_ellipse,
    "create_text": _expect_create_text,
    "create_mtext": _expect_create_mtext,
    "create_polyline": _expect_create_polyline,
    "create_polyline2d": _expect_create_polyline2d,
    "create_polyline2d_deep": _expect_create_polyline2d_deep,
    "create_polyline3d": _expect_create_polyline3d,
    "create_polygonmesh": _expect_create_polygonmesh,
    "create_polyfacemesh": _expect_create_polyfacemesh,
    "create_dimension": _expect_create_dimension,
    "create_spline": _expect_create_spline,
    "create_dimension_aligned": _expect_create_dimension_aligned,
    "create_dimension_radial": _expect_create_dimension_radial,
    "create_dimension_diametric": _expect_create_dimension_diametric,
    "create_dimension_radiallarge": _expect_create_dimension_radiallarge,
    "create_dimension_ordinate": _expect_create_dimension_ordinate,
    "create_leader": _expect_create_leader,
    "create_mline": _expect_create_mline,
    "create_dimension_arc": _expect_create_dimension_arc,
    "create_dimension_angular2line": _expect_create_dimension_angular2line,
    "create_dimension_angular3pt": _expect_create_dimension_angular3pt,
    "create_mleader": _expect_create_mleader,
    "create_blockref": _expect_create_blockref,
    "create_face3d": _expect_create_face3d,
    "create_solid2d": _expect_create_solid2d,
    "create_trace": _expect_create_trace,
    "create_point": _expect_create_point,
    "create_ray": _expect_create_ray,
    "create_xline": _expect_create_xline,
    "append_block_entity": _expect_append_block_entity,
    "create_attribdef": _expect_create_attribdef,
}


def expected_ir_for_op(op_name: str, args: Dict[str, Any]) -> Dict[str, Any]:
    builder = _EXPECTED_ENTITY_BUILDERS.get(op_name)
    if builder is None:
        raise NotImplementedError(
            "no expected-entity builder for op_name %r (wired: %s)"
            % (op_name, sorted(_EXPECTED_ENTITY_BUILDERS)))
    return {"schema": IR_SCHEMA_ID, "entities": [builder(args)]}


def added_entities_ir(pre_ir: Dict[str, Any], post_ir: Dict[str, Any], *,
                      cad_diff_mod=None) -> Dict[str, Any]:
    cd = cad_diff_mod if cad_diff_mod is not None else _import_optional("cad_diff")
    if cd is None or not hasattr(cd, "compute_diff"):
        raise RuntimeError("cad_diff sibling module unavailable")
    diff = cd.compute_diff(pre_ir, post_ir, comparison_basis="handle", diff_scope="full_database")
    added_handles = {r["handle"] for r in diff["changed_handles"] if r["change"] == "added"}
    post_by_handle = {e.get("handle"): e for e in (post_ir.get("entities") or []) if isinstance(e, dict)}
    entities = [post_by_handle[h] for h in sorted(added_handles) if h in post_by_handle]
    return {"schema": IR_SCHEMA_ID, "entities": entities}


def _build_patch(op_name: str, args: Dict[str, Any], dwg_path: str, out_dir: str, *,
                 postconditions: Optional[List[Dict[str, Any]]] = None) -> Dict[str, Any]:
    return {
        "schema": "autocad_mcp.cad_patch.v1",
        "patch_id": "op_roundtrip_probe/%s" % op_name,
        "target_dwg": {
            "original_path": os.path.abspath(dwg_path),
            "staged_path": os.path.join(out_dir, "staged_input.dwg"),
        },
        "operations": [{"step_id": "s1", "operation": op_name, "args": args}],
        "postconditions": (postconditions if postconditions is not None
                           else [{"subject": "entity_count", "op": "delta_eq", "value": 1}]),
        "policy": {"staged_copy": True, "write_mode": "write_copy"},
    }


def probe_roundtrip(op_name: str, args: Dict[str, Any], dwg_path: str, out_dir: str, *,
                    apply_staged: Optional[Callable[[Dict[str, Any], str, str], Dict[str, Any]]] = None,
                    geometry_tolerance: Optional[float] = None,
                    patch_ops_mod=None, cad_diff_mod=None, cad_op_gate_mod=None) -> Dict[str, Any]:
    gate = cad_op_gate_mod if cad_op_gate_mod is not None else _import_optional("cad_op_gate")
    if gate is None:
        return {"schema": SCHEMA_ID, "op_name": op_name, "status": "error", "exit_code": 2,
               "reason": "cad_op_gate sibling module unavailable"}

    native_op = resolve_native_op(op_name, patch_ops_mod=patch_ops_mod)
    if native_op is None:
        return {
            "schema": SCHEMA_ID, "op_name": op_name, "status": gate.STATUS_NOT_IMPLEMENTED,
            "exit_code": gate.EXIT_NOT_IMPLEMENTED,
            "reason": "op_name %r has no live native write handler wired "
                      "(patch_ops.NATIVE_WRITE_OP_MAP)" % op_name,
        }

    try:
        expected_ir = expected_ir_for_op(op_name, args)
    except NotImplementedError as exc:
        return {
            "schema": SCHEMA_ID, "op_name": op_name, "native_op": native_op,
            "status": gate.STATUS_NOT_IMPLEMENTED, "exit_code": gate.EXIT_NOT_IMPLEMENTED,
            "reason": str(exc),
        }

    apply_fn = apply_staged
    if apply_fn is None:
        patch_engine = _import_optional("patch_engine")
        apply_fn = getattr(patch_engine, "apply_staged", None) if patch_engine else None
    if apply_fn is None:
        return {
            "schema": SCHEMA_ID, "op_name": op_name, "native_op": native_op,
            "status": gate.STATUS_NOT_IMPLEMENTED, "exit_code": gate.EXIT_NOT_IMPLEMENTED,
            "reason": "patch_engine.apply_staged unavailable",
        }

    patch = _build_patch(op_name, args, dwg_path, out_dir)
    envelope = apply_fn(patch, dwg_path, out_dir)
    env_status = envelope.get("status")
    if env_status != "ok":
        deferred_reasons = {"not_implemented", "unavailable"}
        exit_code = gate.EXIT_NOT_IMPLEMENTED if env_status in deferred_reasons else gate.EXIT_ERROR
        status = gate.STATUS_NOT_IMPLEMENTED if env_status in deferred_reasons else gate.STATUS_ERROR
        return {
            "schema": SCHEMA_ID, "op_name": op_name, "native_op": native_op,
            "status": status, "exit_code": exit_code,
            "reason": envelope.get("reason"), "envelope_status": env_status,
        }

    orig = envelope.get("original_unchanged") or {}
    if orig and orig.get("unchanged") is False:
        return {
            "schema": SCHEMA_ID, "op_name": op_name, "native_op": native_op,
            "status": gate.STATUS_ORIGINAL_MUTATED, "exit_code": gate.EXIT_ORIGINAL_MUTATED,
            "reason": "original DWG changed during the live apply -- READ-ONLY invariant violated",
            "original_unchanged": orig,
        }

    pre_ir_ref = envelope.get("pre_ir")
    post_ir_ref = envelope.get("post_ir")
    if not pre_ir_ref or not post_ir_ref:
        return {
            "schema": SCHEMA_ID, "op_name": op_name, "native_op": native_op,
            "status": gate.STATUS_ERROR, "exit_code": gate.EXIT_ERROR,
            "reason": "apply_staged envelope reported ok but is missing pre_ir/post_ir",
        }
    pre_ir = _load_ir_maybe(pre_ir_ref)
    post_ir = _load_ir_maybe(post_ir_ref)
    actual_ir = added_entities_ir(pre_ir, post_ir, cad_diff_mod=cad_diff_mod)

    tol = geometry_tolerance if geometry_tolerance is not None else gate.DEFAULT_GEOMETRY_TOLERANCE
    gate_result = gate.check_roundtrip(expected_ir, actual_ir, geometry_tolerance=tol,
                                       cad_diff_mod=cad_diff_mod)

    result = dict(gate_result)
    result.update({
        "schema": SCHEMA_ID, "op_name": op_name, "native_op": native_op,
        "expected_ir": expected_ir, "actual_ir": actual_ir,
        "original_unchanged": orig, "run_dir": out_dir,
    })
    return result


LAYER_RECORD_FIELDS = ("color_index", "linetype", "lineweight",
                       "plottable", "frozen", "off", "locked")


def _layer_by_name(ir: Dict[str, Any], name: str) -> Optional[Dict[str, Any]]:
    return _find_by_name_casefold((ir.get("symbol_tables") or {}).get("layers"), name)


def expected_layer_record(args: Dict[str, Any]) -> Dict[str, Any]:
    return {k: args[k] for k in LAYER_RECORD_FIELDS if k in args}


def layer_record_diff(expected: Dict[str, Any],
                      actual: Optional[Dict[str, Any]]) -> List[str]:
    if actual is None:
        return sorted(expected)
    return sorted(k for k, v in expected.items() if actual.get(k) != v)


def probe_layer_roundtrip(args: Dict[str, Any], dwg_path: str, out_dir: str, *,
                          apply_staged: Optional[Callable[[Dict[str, Any], str, str], Dict[str, Any]]] = None,
                          patch_ops_mod=None, cad_op_gate_mod=None) -> Dict[str, Any]:
    gate = cad_op_gate_mod if cad_op_gate_mod is not None else _import_optional("cad_op_gate")
    if gate is None:
        return {"schema": SCHEMA_ID, "op_name": "create_layer", "status": "error",
                "exit_code": 2, "reason": "cad_op_gate sibling module unavailable"}

    native_op = resolve_native_op("create_layer", patch_ops_mod=patch_ops_mod)
    if native_op is None:
        return {
            "schema": SCHEMA_ID, "op_name": "create_layer", "status": gate.STATUS_NOT_IMPLEMENTED,
            "exit_code": gate.EXIT_NOT_IMPLEMENTED,
            "reason": "create_layer has no live native write handler wired "
                      "(patch_ops.NATIVE_WRITE_OP_MAP)",
        }

    name = args.get("name")
    if not name:
        return {"schema": SCHEMA_ID, "op_name": "create_layer", "native_op": native_op,
                "status": gate.STATUS_ERROR, "exit_code": gate.EXIT_ERROR,
                "reason": "args['name'] is required"}

    apply_fn = apply_staged
    if apply_fn is None:
        patch_engine = _import_optional("patch_engine")
        apply_fn = getattr(patch_engine, "apply_staged", None) if patch_engine else None
    if apply_fn is None:
        return {
            "schema": SCHEMA_ID, "op_name": "create_layer", "native_op": native_op,
            "status": gate.STATUS_NOT_IMPLEMENTED, "exit_code": gate.EXIT_NOT_IMPLEMENTED,
            "reason": "patch_engine.apply_staged unavailable",
        }

    patch = _build_patch("create_layer", args, dwg_path, out_dir,
                         postconditions=[{"subject": "layer_exists", "op": "exists", "value": name}])
    envelope = apply_fn(patch, dwg_path, out_dir)
    env_status = envelope.get("status")
    if env_status != "ok":
        deferred_reasons = {"not_implemented", "unavailable"}
        exit_code = gate.EXIT_NOT_IMPLEMENTED if env_status in deferred_reasons else gate.EXIT_ERROR
        status = gate.STATUS_NOT_IMPLEMENTED if env_status in deferred_reasons else gate.STATUS_ERROR
        return {
            "schema": SCHEMA_ID, "op_name": "create_layer", "native_op": native_op,
            "status": status, "exit_code": exit_code,
            "reason": envelope.get("reason"), "envelope_status": env_status,
        }

    orig = envelope.get("original_unchanged") or {}
    if orig and orig.get("unchanged") is False:
        return {
            "schema": SCHEMA_ID, "op_name": "create_layer", "native_op": native_op,
            "status": gate.STATUS_ORIGINAL_MUTATED, "exit_code": gate.EXIT_ORIGINAL_MUTATED,
            "reason": "original DWG changed during the live apply -- READ-ONLY invariant violated",
            "original_unchanged": orig,
        }

    post_ir_ref = envelope.get("post_ir")
    if not post_ir_ref:
        return {
            "schema": SCHEMA_ID, "op_name": "create_layer", "native_op": native_op,
            "status": gate.STATUS_ERROR, "exit_code": gate.EXIT_ERROR,
            "reason": "apply_staged envelope reported ok but is missing post_ir",
        }
    post_ir = _load_ir_maybe(post_ir_ref)
    actual = _layer_by_name(post_ir, name)
    expected = expected_layer_record(args)
    diff = layer_record_diff(expected, actual)

    result: Dict[str, Any] = {
        "schema": SCHEMA_ID, "op_name": "create_layer", "native_op": native_op,
        "layer_name": name, "expected": expected, "actual": actual, "record_diff": diff,
        "original_unchanged": orig, "run_dir": out_dir,
        "staged_output": envelope.get("staged_output"),
    }
    if actual is None:
        result.update(status=gate.STATUS_HOLLOW, exit_code=gate.EXIT_HOLLOW,
                      reason="layer %r not found in symbol_tables.layers[] after the write" % name)
    elif diff:
        result.update(status=gate.STATUS_FAIL, exit_code=gate.EXIT_FAIL,
                      reason="record-diff is non-zero: field(s) %s do not match what was written"
                             % diff)
    else:
        result.update(status=gate.STATUS_OK, exit_code=gate.EXIT_OK)
    return result


def probe_layer_mutation(name: str, baseline_args: Dict[str, Any], change_args: Dict[str, Any],
                         dwg_path: str, out_dir: str, *,
                         apply_staged: Optional[Callable[[Dict[str, Any], str, str], Dict[str, Any]]] = None,
                         patch_ops_mod=None, cad_op_gate_mod=None) -> Dict[str, Any]:
    gate = cad_op_gate_mod if cad_op_gate_mod is not None else _import_optional("cad_op_gate")
    if gate is None:
        return {"schema": SCHEMA_ID, "op_name": "create_layer", "status": "error",
                "exit_code": 2, "reason": "cad_op_gate sibling module unavailable"}

    out_dir1 = os.path.join(out_dir, "step1_baseline")
    step1 = probe_layer_roundtrip(dict(baseline_args, name=name), dwg_path, out_dir1,
                                  apply_staged=apply_staged, patch_ops_mod=patch_ops_mod,
                                  cad_op_gate_mod=gate)
    if step1["status"] != gate.STATUS_OK:
        step1["reason"] = "baseline step failed: %s" % step1.get("reason")
        return step1
    staged_after_1 = step1.get("staged_output")
    if not staged_after_1:
        return {"schema": SCHEMA_ID, "op_name": "create_layer", "status": gate.STATUS_ERROR,
                "exit_code": gate.EXIT_ERROR, "reason": "baseline step produced no staged_output"}

    apply_fn = apply_staged
    if apply_fn is None:
        patch_engine = _import_optional("patch_engine")
        apply_fn = getattr(patch_engine, "apply_staged", None) if patch_engine else None
    if apply_fn is None:
        return {"schema": SCHEMA_ID, "op_name": "create_layer", "status": gate.STATUS_NOT_IMPLEMENTED,
                "exit_code": gate.EXIT_NOT_IMPLEMENTED, "reason": "patch_engine.apply_staged unavailable"}
    native_op = resolve_native_op("create_layer", patch_ops_mod=patch_ops_mod)

    out_dir2 = os.path.join(out_dir, "step2_change")
    change_full_args = dict(change_args, name=name)
    patch2 = _build_patch("create_layer", change_full_args, staged_after_1, out_dir2,
                          postconditions=[{"subject": "layer_exists", "op": "exists", "value": name}])
    envelope2 = apply_fn(patch2, staged_after_1, out_dir2)
    if envelope2.get("status") != "ok":
        return {
            "schema": SCHEMA_ID, "op_name": "create_layer", "native_op": native_op,
            "status": gate.STATUS_ERROR, "exit_code": gate.EXIT_ERROR,
            "reason": "mutation step failed: %s" % envelope2.get("reason"),
            "envelope_status": envelope2.get("status"),
        }
    orig2 = envelope2.get("original_unchanged") or {}
    if orig2 and orig2.get("unchanged") is False:
        return {
            "schema": SCHEMA_ID, "op_name": "create_layer", "native_op": native_op,
            "status": gate.STATUS_ORIGINAL_MUTATED, "exit_code": gate.EXIT_ORIGINAL_MUTATED,
            "reason": "step 1's staged_output changed during step 2's apply -- "
                      "READ-ONLY invariant violated at the chain link",
            "original_unchanged": orig2,
        }

    pre_ir_ref = envelope2.get("pre_ir")
    post_ir_ref = envelope2.get("post_ir")
    if not pre_ir_ref or not post_ir_ref:
        return {
            "schema": SCHEMA_ID, "op_name": "create_layer", "native_op": native_op,
            "status": gate.STATUS_ERROR, "exit_code": gate.EXIT_ERROR,
            "reason": "mutation step envelope missing pre_ir/post_ir",
        }
    pre_ir = _load_ir_maybe(pre_ir_ref)
    post_ir = _load_ir_maybe(post_ir_ref)
    pre_rec = _layer_by_name(pre_ir, name)
    post_rec = _layer_by_name(post_ir, name)

    result: Dict[str, Any] = {
        "schema": SCHEMA_ID, "op_name": "create_layer", "native_op": native_op,
        "layer_name": name, "pre_record": pre_rec, "post_record": post_rec, "run_dir": out_dir,
    }
    if pre_rec is None or post_rec is None:
        result.update(status=gate.STATUS_HOLLOW, exit_code=gate.EXIT_HOLLOW,
                      reason="layer %r missing from pre_ir and/or post_ir" % name)
        return result

    requested = layer_record_diff({k: change_args[k] for k in LAYER_RECORD_FIELDS if k in change_args},
                                  post_rec)
    all_changed = sorted(k for k in LAYER_RECORD_FIELDS if pre_rec.get(k) != post_rec.get(k))
    expected_changed = sorted(change_args.keys())
    result["changed_fields"] = all_changed
    if requested:
        result.update(status=gate.STATUS_HOLLOW, exit_code=gate.EXIT_HOLLOW,
                      reason="the requested change to %s was not detected on re-extraction "
                             "(invisible data)" % requested)
    elif all_changed != expected_changed:
        result.update(status=gate.STATUS_IRRECONSTRUCTIBLE, exit_code=gate.EXIT_IRRECONSTRUCTIBLE,
                      reason="expected exactly the changed field set %s, observed %s"
                             % (expected_changed, all_changed))
    else:
        result.update(status=gate.STATUS_OK, exit_code=gate.EXIT_OK)
    return result


DIMSTYLE_RECORD_FIELDS = (
    "dimtxt", "dimasz", "dimexe", "dimexo", "dimdec",
    "dimscale", "dimclrd", "dimclre", "dimclrt", "dimse1",
    "dimaltf", "dimaltrnd", "dimcen", "dimdle", "dimdli", "dimgap",
    "dimjogang", "dimlfac", "dimrnd", "dimtfac", "dimtm", "dimtp",
    "dimtsz", "dimtvp", "dimfxlen", "dimmzf", "dimaltmzf",
    "dimadec", "dimaltd", "dimalttd", "dimalttz", "dimaltu", "dimaltz",
    "dimarcsym", "dimatfit", "dimaunit", "dimazin", "dimfrac", "dimjust",
    "dimlunit", "dimtad", "dimtdec", "dimtfill", "dimtmove", "dimtolj",
    "dimtzin", "dimzin",
    "dimalt", "dimlim", "dimsah", "dimsd1", "dimsd2", "dimse2", "dimsoxd",
    "dimtih", "dimtix", "dimtofl", "dimtoh", "dimtol", "dimupt",
    "dimfxlenon", "dimtxtdirection",
    "dimapost", "dimpost", "dimmzs", "dimaltmzs", "dimdsep",
    "dimtfillclr", "dimlwd", "dimlwe",
    "dimblk", "dimblk1", "dimblk2", "dimldrblk",
    "dimltype", "dimltex1", "dimltex2", "dimtxsty",
)


def _dimstyle_by_name(ir: Dict[str, Any], name: str) -> Optional[Dict[str, Any]]:
    return _find_by_name_casefold((ir.get("symbol_tables") or {}).get("dim_styles"), name)


def expected_dimstyle_record(args: Dict[str, Any]) -> Dict[str, Any]:
    return {k: args[k] for k in DIMSTYLE_RECORD_FIELDS if k in args}


dimstyle_record_diff = layer_record_diff


def probe_dimstyle_roundtrip(args: Dict[str, Any], dwg_path: str, out_dir: str, *,
                             apply_staged: Optional[Callable[[Dict[str, Any], str, str], Dict[str, Any]]] = None,
                             patch_ops_mod=None, cad_op_gate_mod=None) -> Dict[str, Any]:
    gate = cad_op_gate_mod if cad_op_gate_mod is not None else _import_optional("cad_op_gate")
    if gate is None:
        return {"schema": SCHEMA_ID, "op_name": "create_dimstyle", "status": "error",
                "exit_code": 2, "reason": "cad_op_gate sibling module unavailable"}

    native_op = resolve_native_op("create_dimstyle", patch_ops_mod=patch_ops_mod)
    if native_op is None:
        return {
            "schema": SCHEMA_ID, "op_name": "create_dimstyle", "status": gate.STATUS_NOT_IMPLEMENTED,
            "exit_code": gate.EXIT_NOT_IMPLEMENTED,
            "reason": "create_dimstyle has no live native write handler wired "
                      "(patch_ops.NATIVE_WRITE_OP_MAP)",
        }

    name = args.get("name")
    if not name:
        return {"schema": SCHEMA_ID, "op_name": "create_dimstyle", "native_op": native_op,
                "status": gate.STATUS_ERROR, "exit_code": gate.EXIT_ERROR,
                "reason": "args['name'] is required"}

    apply_fn = apply_staged
    if apply_fn is None:
        patch_engine = _import_optional("patch_engine")
        apply_fn = getattr(patch_engine, "apply_staged", None) if patch_engine else None
    if apply_fn is None:
        return {
            "schema": SCHEMA_ID, "op_name": "create_dimstyle", "native_op": native_op,
            "status": gate.STATUS_NOT_IMPLEMENTED, "exit_code": gate.EXIT_NOT_IMPLEMENTED,
            "reason": "patch_engine.apply_staged unavailable",
        }

    patch = _build_patch("create_dimstyle", args, dwg_path, out_dir,
                         postconditions=[{"subject": "dimstyle_exists", "op": "exists", "value": name}])
    envelope = apply_fn(patch, dwg_path, out_dir)
    env_status = envelope.get("status")
    if env_status != "ok":
        deferred_reasons = {"not_implemented", "unavailable"}
        exit_code = gate.EXIT_NOT_IMPLEMENTED if env_status in deferred_reasons else gate.EXIT_ERROR
        status = gate.STATUS_NOT_IMPLEMENTED if env_status in deferred_reasons else gate.STATUS_ERROR
        return {
            "schema": SCHEMA_ID, "op_name": "create_dimstyle", "native_op": native_op,
            "status": status, "exit_code": exit_code,
            "reason": envelope.get("reason"), "envelope_status": env_status,
        }

    orig = envelope.get("original_unchanged") or {}
    if orig and orig.get("unchanged") is False:
        return {
            "schema": SCHEMA_ID, "op_name": "create_dimstyle", "native_op": native_op,
            "status": gate.STATUS_ORIGINAL_MUTATED, "exit_code": gate.EXIT_ORIGINAL_MUTATED,
            "reason": "original DWG changed during the live apply -- READ-ONLY invariant violated",
            "original_unchanged": orig,
        }

    post_ir_ref = envelope.get("post_ir")
    if not post_ir_ref:
        return {
            "schema": SCHEMA_ID, "op_name": "create_dimstyle", "native_op": native_op,
            "status": gate.STATUS_ERROR, "exit_code": gate.EXIT_ERROR,
            "reason": "apply_staged envelope reported ok but is missing post_ir",
        }
    post_ir = _load_ir_maybe(post_ir_ref)
    actual = _dimstyle_by_name(post_ir, name)
    expected = expected_dimstyle_record(args)
    diff = dimstyle_record_diff(expected, actual)

    result: Dict[str, Any] = {
        "schema": SCHEMA_ID, "op_name": "create_dimstyle", "native_op": native_op,
        "dimstyle_name": name, "expected": expected, "actual": actual, "record_diff": diff,
        "original_unchanged": orig, "run_dir": out_dir,
        "staged_output": envelope.get("staged_output"),
    }
    if actual is None:
        result.update(status=gate.STATUS_HOLLOW, exit_code=gate.EXIT_HOLLOW,
                      reason="dimstyle %r not found in symbol_tables.dim_styles[] after the write" % name)
    elif diff:
        result.update(status=gate.STATUS_FAIL, exit_code=gate.EXIT_FAIL,
                      reason="record-diff is non-zero: field(s) %s do not match what was written"
                             % diff)
    else:
        result.update(status=gate.STATUS_OK, exit_code=gate.EXIT_OK)
    return result


def probe_dimstyle_mutation(name: str, baseline_args: Dict[str, Any], change_args: Dict[str, Any],
                            dwg_path: str, out_dir: str, *,
                            apply_staged: Optional[Callable[[Dict[str, Any], str, str], Dict[str, Any]]] = None,
                            patch_ops_mod=None, cad_op_gate_mod=None) -> Dict[str, Any]:
    gate = cad_op_gate_mod if cad_op_gate_mod is not None else _import_optional("cad_op_gate")
    if gate is None:
        return {"schema": SCHEMA_ID, "op_name": "create_dimstyle", "status": "error",
                "exit_code": 2, "reason": "cad_op_gate sibling module unavailable"}

    out_dir1 = os.path.join(out_dir, "step1_baseline")
    step1 = probe_dimstyle_roundtrip(dict(baseline_args, name=name), dwg_path, out_dir1,
                                     apply_staged=apply_staged, patch_ops_mod=patch_ops_mod,
                                     cad_op_gate_mod=gate)
    if step1["status"] != gate.STATUS_OK:
        step1["reason"] = "baseline step failed: %s" % step1.get("reason")
        return step1
    staged_after_1 = step1.get("staged_output")
    if not staged_after_1:
        return {"schema": SCHEMA_ID, "op_name": "create_dimstyle", "status": gate.STATUS_ERROR,
                "exit_code": gate.EXIT_ERROR, "reason": "baseline step produced no staged_output"}

    apply_fn = apply_staged
    if apply_fn is None:
        patch_engine = _import_optional("patch_engine")
        apply_fn = getattr(patch_engine, "apply_staged", None) if patch_engine else None
    if apply_fn is None:
        return {"schema": SCHEMA_ID, "op_name": "create_dimstyle", "status": gate.STATUS_NOT_IMPLEMENTED,
                "exit_code": gate.EXIT_NOT_IMPLEMENTED, "reason": "patch_engine.apply_staged unavailable"}
    native_op = resolve_native_op("create_dimstyle", patch_ops_mod=patch_ops_mod)

    out_dir2 = os.path.join(out_dir, "step2_change")
    change_full_args = dict(change_args, name=name)
    patch2 = _build_patch("create_dimstyle", change_full_args, staged_after_1, out_dir2,
                          postconditions=[{"subject": "dimstyle_exists", "op": "exists", "value": name}])
    envelope2 = apply_fn(patch2, staged_after_1, out_dir2)
    if envelope2.get("status") != "ok":
        return {
            "schema": SCHEMA_ID, "op_name": "create_dimstyle", "native_op": native_op,
            "status": gate.STATUS_ERROR, "exit_code": gate.EXIT_ERROR,
            "reason": "mutation step failed: %s" % envelope2.get("reason"),
            "envelope_status": envelope2.get("status"),
        }
    orig2 = envelope2.get("original_unchanged") or {}
    if orig2 and orig2.get("unchanged") is False:
        return {
            "schema": SCHEMA_ID, "op_name": "create_dimstyle", "native_op": native_op,
            "status": gate.STATUS_ORIGINAL_MUTATED, "exit_code": gate.EXIT_ORIGINAL_MUTATED,
            "reason": "step 1's staged_output changed during step 2's apply -- "
                      "READ-ONLY invariant violated at the chain link",
            "original_unchanged": orig2,
        }

    pre_ir_ref = envelope2.get("pre_ir")
    post_ir_ref = envelope2.get("post_ir")
    if not pre_ir_ref or not post_ir_ref:
        return {
            "schema": SCHEMA_ID, "op_name": "create_dimstyle", "native_op": native_op,
            "status": gate.STATUS_ERROR, "exit_code": gate.EXIT_ERROR,
            "reason": "mutation step envelope missing pre_ir/post_ir",
        }
    pre_ir = _load_ir_maybe(pre_ir_ref)
    post_ir = _load_ir_maybe(post_ir_ref)
    pre_rec = _dimstyle_by_name(pre_ir, name)
    post_rec = _dimstyle_by_name(post_ir, name)

    result: Dict[str, Any] = {
        "schema": SCHEMA_ID, "op_name": "create_dimstyle", "native_op": native_op,
        "dimstyle_name": name, "pre_record": pre_rec, "post_record": post_rec, "run_dir": out_dir,
    }
    if pre_rec is None or post_rec is None:
        result.update(status=gate.STATUS_HOLLOW, exit_code=gate.EXIT_HOLLOW,
                      reason="dimstyle %r missing from pre_ir and/or post_ir" % name)
        return result

    requested = dimstyle_record_diff(
        {k: change_args[k] for k in DIMSTYLE_RECORD_FIELDS if k in change_args}, post_rec)
    all_changed = sorted(k for k in DIMSTYLE_RECORD_FIELDS if pre_rec.get(k) != post_rec.get(k))
    expected_changed = sorted(change_args.keys())
    result["changed_fields"] = all_changed
    if requested:
        result.update(status=gate.STATUS_HOLLOW, exit_code=gate.EXIT_HOLLOW,
                      reason="the requested change to %s was not detected on re-extraction "
                             "(invisible data)" % requested)
    elif all_changed != expected_changed:
        result.update(status=gate.STATUS_IRRECONSTRUCTIBLE, exit_code=gate.EXIT_IRRECONSTRUCTIBLE,
                      reason="expected exactly the changed field set %s, observed %s"
                             % (expected_changed, all_changed))
    else:
        result.update(status=gate.STATUS_OK, exit_code=gate.EXIT_OK)
    return result


UCS_RECORD_FIELDS = ("origin", "x_axis", "y_axis")


def _ucs_by_name(ir: Dict[str, Any], name: str) -> Optional[Dict[str, Any]]:
    return _find_by_name_casefold((ir.get("symbol_tables") or {}).get("ucs"), name)


def expected_ucs_record(args: Dict[str, Any]) -> Dict[str, Any]:
    return {k: args[k] for k in UCS_RECORD_FIELDS if k in args}


ucs_record_diff = layer_record_diff


def probe_ucs_roundtrip(args: Dict[str, Any], dwg_path: str, out_dir: str, *,
                        apply_staged: Optional[Callable[[Dict[str, Any], str, str], Dict[str, Any]]] = None,
                        patch_ops_mod=None, cad_op_gate_mod=None) -> Dict[str, Any]:
    gate = cad_op_gate_mod if cad_op_gate_mod is not None else _import_optional("cad_op_gate")
    if gate is None:
        return {"schema": SCHEMA_ID, "op_name": "create_ucs", "status": "error",
                "exit_code": 2, "reason": "cad_op_gate sibling module unavailable"}

    native_op = resolve_native_op("create_ucs", patch_ops_mod=patch_ops_mod)
    if native_op is None:
        return {
            "schema": SCHEMA_ID, "op_name": "create_ucs", "status": gate.STATUS_NOT_IMPLEMENTED,
            "exit_code": gate.EXIT_NOT_IMPLEMENTED,
            "reason": "create_ucs has no live native write handler wired "
                      "(patch_ops.NATIVE_WRITE_OP_MAP)",
        }

    name = args.get("name")
    if not name:
        return {"schema": SCHEMA_ID, "op_name": "create_ucs", "native_op": native_op,
                "status": gate.STATUS_ERROR, "exit_code": gate.EXIT_ERROR,
                "reason": "args['name'] is required"}

    apply_fn = apply_staged
    if apply_fn is None:
        patch_engine = _import_optional("patch_engine")
        apply_fn = getattr(patch_engine, "apply_staged", None) if patch_engine else None
    if apply_fn is None:
        return {
            "schema": SCHEMA_ID, "op_name": "create_ucs", "native_op": native_op,
            "status": gate.STATUS_NOT_IMPLEMENTED, "exit_code": gate.EXIT_NOT_IMPLEMENTED,
            "reason": "patch_engine.apply_staged unavailable",
        }

    patch = _build_patch("create_ucs", args, dwg_path, out_dir,
                         postconditions=[{"subject": "ucs_exists", "op": "exists", "value": name}])
    envelope = apply_fn(patch, dwg_path, out_dir)
    env_status = envelope.get("status")
    if env_status != "ok":
        deferred_reasons = {"not_implemented", "unavailable"}
        exit_code = gate.EXIT_NOT_IMPLEMENTED if env_status in deferred_reasons else gate.EXIT_ERROR
        status = gate.STATUS_NOT_IMPLEMENTED if env_status in deferred_reasons else gate.STATUS_ERROR
        return {
            "schema": SCHEMA_ID, "op_name": "create_ucs", "native_op": native_op,
            "status": status, "exit_code": exit_code,
            "reason": envelope.get("reason"), "envelope_status": env_status,
        }

    orig = envelope.get("original_unchanged") or {}
    if orig and orig.get("unchanged") is False:
        return {
            "schema": SCHEMA_ID, "op_name": "create_ucs", "native_op": native_op,
            "status": gate.STATUS_ORIGINAL_MUTATED, "exit_code": gate.EXIT_ORIGINAL_MUTATED,
            "reason": "original DWG changed during the live apply -- READ-ONLY invariant violated",
            "original_unchanged": orig,
        }

    post_ir_ref = envelope.get("post_ir")
    if not post_ir_ref:
        return {
            "schema": SCHEMA_ID, "op_name": "create_ucs", "native_op": native_op,
            "status": gate.STATUS_ERROR, "exit_code": gate.EXIT_ERROR,
            "reason": "apply_staged envelope reported ok but is missing post_ir",
        }
    post_ir = _load_ir_maybe(post_ir_ref)
    actual = _ucs_by_name(post_ir, name)
    expected = expected_ucs_record(args)
    diff = ucs_record_diff(expected, actual)

    result: Dict[str, Any] = {
        "schema": SCHEMA_ID, "op_name": "create_ucs", "native_op": native_op,
        "ucs_name": name, "expected": expected, "actual": actual, "record_diff": diff,
        "original_unchanged": orig, "run_dir": out_dir,
        "staged_output": envelope.get("staged_output"),
    }
    if actual is None:
        result.update(status=gate.STATUS_HOLLOW, exit_code=gate.EXIT_HOLLOW,
                      reason="ucs %r not found in symbol_tables.ucs[] after the write" % name)
    elif diff:
        result.update(status=gate.STATUS_FAIL, exit_code=gate.EXIT_FAIL,
                      reason="record-diff is non-zero: field(s) %s do not match what was written"
                             % diff)
    else:
        result.update(status=gate.STATUS_OK, exit_code=gate.EXIT_OK)
    return result


def probe_ucs_mutation(name: str, baseline_args: Dict[str, Any], change_args: Dict[str, Any],
                       dwg_path: str, out_dir: str, *,
                       apply_staged: Optional[Callable[[Dict[str, Any], str, str], Dict[str, Any]]] = None,
                       patch_ops_mod=None, cad_op_gate_mod=None) -> Dict[str, Any]:
    gate = cad_op_gate_mod if cad_op_gate_mod is not None else _import_optional("cad_op_gate")
    if gate is None:
        return {"schema": SCHEMA_ID, "op_name": "create_ucs", "status": "error",
                "exit_code": 2, "reason": "cad_op_gate sibling module unavailable"}

    out_dir1 = os.path.join(out_dir, "step1_baseline")
    step1 = probe_ucs_roundtrip(dict(baseline_args, name=name), dwg_path, out_dir1,
                               apply_staged=apply_staged, patch_ops_mod=patch_ops_mod,
                               cad_op_gate_mod=gate)
    if step1["status"] != gate.STATUS_OK:
        step1["reason"] = "baseline step failed: %s" % step1.get("reason")
        return step1
    staged_after_1 = step1.get("staged_output")
    if not staged_after_1:
        return {"schema": SCHEMA_ID, "op_name": "create_ucs", "status": gate.STATUS_ERROR,
                "exit_code": gate.EXIT_ERROR, "reason": "baseline step produced no staged_output"}

    apply_fn = apply_staged
    if apply_fn is None:
        patch_engine = _import_optional("patch_engine")
        apply_fn = getattr(patch_engine, "apply_staged", None) if patch_engine else None
    if apply_fn is None:
        return {"schema": SCHEMA_ID, "op_name": "create_ucs", "status": gate.STATUS_NOT_IMPLEMENTED,
                "exit_code": gate.EXIT_NOT_IMPLEMENTED, "reason": "patch_engine.apply_staged unavailable"}
    native_op = resolve_native_op("create_ucs", patch_ops_mod=patch_ops_mod)

    out_dir2 = os.path.join(out_dir, "step2_change")
    change_full_args = dict(change_args, name=name)
    patch2 = _build_patch("create_ucs", change_full_args, staged_after_1, out_dir2,
                          postconditions=[{"subject": "ucs_exists", "op": "exists", "value": name}])
    envelope2 = apply_fn(patch2, staged_after_1, out_dir2)
    if envelope2.get("status") != "ok":
        return {
            "schema": SCHEMA_ID, "op_name": "create_ucs", "native_op": native_op,
            "status": gate.STATUS_ERROR, "exit_code": gate.EXIT_ERROR,
            "reason": "mutation step failed: %s" % envelope2.get("reason"),
            "envelope_status": envelope2.get("status"),
        }
    orig2 = envelope2.get("original_unchanged") or {}
    if orig2 and orig2.get("unchanged") is False:
        return {
            "schema": SCHEMA_ID, "op_name": "create_ucs", "native_op": native_op,
            "status": gate.STATUS_ORIGINAL_MUTATED, "exit_code": gate.EXIT_ORIGINAL_MUTATED,
            "reason": "step 1's staged_output changed during step 2's apply -- "
                      "READ-ONLY invariant violated at the chain link",
            "original_unchanged": orig2,
        }

    pre_ir_ref = envelope2.get("pre_ir")
    post_ir_ref = envelope2.get("post_ir")
    if not pre_ir_ref or not post_ir_ref:
        return {
            "schema": SCHEMA_ID, "op_name": "create_ucs", "native_op": native_op,
            "status": gate.STATUS_ERROR, "exit_code": gate.EXIT_ERROR,
            "reason": "mutation step envelope missing pre_ir/post_ir",
        }
    pre_ir = _load_ir_maybe(pre_ir_ref)
    post_ir = _load_ir_maybe(post_ir_ref)
    pre_rec = _ucs_by_name(pre_ir, name)
    post_rec = _ucs_by_name(post_ir, name)

    result: Dict[str, Any] = {
        "schema": SCHEMA_ID, "op_name": "create_ucs", "native_op": native_op,
        "ucs_name": name, "pre_record": pre_rec, "post_record": post_rec, "run_dir": out_dir,
    }
    if pre_rec is None or post_rec is None:
        result.update(status=gate.STATUS_HOLLOW, exit_code=gate.EXIT_HOLLOW,
                      reason="ucs %r missing from pre_ir and/or post_ir" % name)
        return result

    requested = ucs_record_diff(
        {k: change_args[k] for k in UCS_RECORD_FIELDS if k in change_args}, post_rec)
    all_changed = sorted(k for k in UCS_RECORD_FIELDS if pre_rec.get(k) != post_rec.get(k))
    expected_changed = sorted(change_args.keys())
    result["changed_fields"] = all_changed
    if requested:
        result.update(status=gate.STATUS_HOLLOW, exit_code=gate.EXIT_HOLLOW,
                      reason="the requested change to %s was not detected on re-extraction "
                             "(invisible data)" % requested)
    elif all_changed != expected_changed:
        result.update(status=gate.STATUS_IRRECONSTRUCTIBLE, exit_code=gate.EXIT_IRRECONSTRUCTIBLE,
                      reason="expected exactly the changed field set %s, observed %s"
                             % (expected_changed, all_changed))
    else:
        result.update(status=gate.STATUS_OK, exit_code=gate.EXIT_OK)
    return result


VIEW_RECORD_FIELDS = ("center", "height", "width", "target", "view_direction",
                      "twist", "lens_length", "perspective_enabled",
                      "front_clip_distance", "front_clip_enabled",
                      "back_clip_distance", "back_clip_enabled")


def _view_by_name(ir: Dict[str, Any], name: str) -> Optional[Dict[str, Any]]:
    return _find_by_name_casefold((ir.get("symbol_tables") or {}).get("views"), name)


def expected_view_record(args: Dict[str, Any]) -> Dict[str, Any]:
    return {k: args[k] for k in VIEW_RECORD_FIELDS if k in args}


view_record_diff = layer_record_diff


def probe_view_roundtrip(args: Dict[str, Any], dwg_path: str, out_dir: str, *,
                         apply_staged: Optional[Callable[[Dict[str, Any], str, str], Dict[str, Any]]] = None,
                         patch_ops_mod=None, cad_op_gate_mod=None) -> Dict[str, Any]:
    gate = cad_op_gate_mod if cad_op_gate_mod is not None else _import_optional("cad_op_gate")
    if gate is None:
        return {"schema": SCHEMA_ID, "op_name": "create_view", "status": "error",
                "exit_code": 2, "reason": "cad_op_gate sibling module unavailable"}

    native_op = resolve_native_op("create_view", patch_ops_mod=patch_ops_mod)
    if native_op is None:
        return {
            "schema": SCHEMA_ID, "op_name": "create_view", "status": gate.STATUS_NOT_IMPLEMENTED,
            "exit_code": gate.EXIT_NOT_IMPLEMENTED,
            "reason": "create_view has no live native write handler wired "
                      "(patch_ops.NATIVE_WRITE_OP_MAP)",
        }

    name = args.get("name")
    if not name:
        return {"schema": SCHEMA_ID, "op_name": "create_view", "native_op": native_op,
                "status": gate.STATUS_ERROR, "exit_code": gate.EXIT_ERROR,
                "reason": "args['name'] is required"}

    apply_fn = apply_staged
    if apply_fn is None:
        patch_engine = _import_optional("patch_engine")
        apply_fn = getattr(patch_engine, "apply_staged", None) if patch_engine else None
    if apply_fn is None:
        return {
            "schema": SCHEMA_ID, "op_name": "create_view", "native_op": native_op,
            "status": gate.STATUS_NOT_IMPLEMENTED, "exit_code": gate.EXIT_NOT_IMPLEMENTED,
            "reason": "patch_engine.apply_staged unavailable",
        }

    patch = _build_patch("create_view", args, dwg_path, out_dir,
                         postconditions=[{"subject": "view_exists", "op": "exists", "value": name}])
    envelope = apply_fn(patch, dwg_path, out_dir)
    env_status = envelope.get("status")
    if env_status != "ok":
        deferred_reasons = {"not_implemented", "unavailable"}
        exit_code = gate.EXIT_NOT_IMPLEMENTED if env_status in deferred_reasons else gate.EXIT_ERROR
        status = gate.STATUS_NOT_IMPLEMENTED if env_status in deferred_reasons else gate.STATUS_ERROR
        return {
            "schema": SCHEMA_ID, "op_name": "create_view", "native_op": native_op,
            "status": status, "exit_code": exit_code,
            "reason": envelope.get("reason"), "envelope_status": env_status,
        }

    orig = envelope.get("original_unchanged") or {}
    if orig and orig.get("unchanged") is False:
        return {
            "schema": SCHEMA_ID, "op_name": "create_view", "native_op": native_op,
            "status": gate.STATUS_ORIGINAL_MUTATED, "exit_code": gate.EXIT_ORIGINAL_MUTATED,
            "reason": "original DWG changed during the live apply -- READ-ONLY invariant violated",
            "original_unchanged": orig,
        }

    post_ir_ref = envelope.get("post_ir")
    if not post_ir_ref:
        return {
            "schema": SCHEMA_ID, "op_name": "create_view", "native_op": native_op,
            "status": gate.STATUS_ERROR, "exit_code": gate.EXIT_ERROR,
            "reason": "apply_staged envelope reported ok but is missing post_ir",
        }
    post_ir = _load_ir_maybe(post_ir_ref)
    actual = _view_by_name(post_ir, name)
    expected = expected_view_record(args)
    diff = view_record_diff(expected, actual)

    result: Dict[str, Any] = {
        "schema": SCHEMA_ID, "op_name": "create_view", "native_op": native_op,
        "view_name": name, "expected": expected, "actual": actual, "record_diff": diff,
        "original_unchanged": orig, "run_dir": out_dir,
        "staged_output": envelope.get("staged_output"),
    }
    if actual is None:
        result.update(status=gate.STATUS_HOLLOW, exit_code=gate.EXIT_HOLLOW,
                      reason="view %r not found in symbol_tables.views[] after the write" % name)
    elif diff:
        result.update(status=gate.STATUS_FAIL, exit_code=gate.EXIT_FAIL,
                      reason="record-diff is non-zero: field(s) %s do not match what was written"
                             % diff)
    else:
        result.update(status=gate.STATUS_OK, exit_code=gate.EXIT_OK)
    return result


def probe_view_mutation(name: str, baseline_args: Dict[str, Any], change_args: Dict[str, Any],
                        dwg_path: str, out_dir: str, *,
                        apply_staged: Optional[Callable[[Dict[str, Any], str, str], Dict[str, Any]]] = None,
                        patch_ops_mod=None, cad_op_gate_mod=None) -> Dict[str, Any]:
    gate = cad_op_gate_mod if cad_op_gate_mod is not None else _import_optional("cad_op_gate")
    if gate is None:
        return {"schema": SCHEMA_ID, "op_name": "create_view", "status": "error",
                "exit_code": 2, "reason": "cad_op_gate sibling module unavailable"}

    out_dir1 = os.path.join(out_dir, "step1_baseline")
    step1 = probe_view_roundtrip(dict(baseline_args, name=name), dwg_path, out_dir1,
                                 apply_staged=apply_staged, patch_ops_mod=patch_ops_mod,
                                 cad_op_gate_mod=gate)
    if step1["status"] != gate.STATUS_OK:
        step1["reason"] = "baseline step failed: %s" % step1.get("reason")
        return step1
    staged_after_1 = step1.get("staged_output")
    if not staged_after_1:
        return {"schema": SCHEMA_ID, "op_name": "create_view", "status": gate.STATUS_ERROR,
                "exit_code": gate.EXIT_ERROR, "reason": "baseline step produced no staged_output"}

    apply_fn = apply_staged
    if apply_fn is None:
        patch_engine = _import_optional("patch_engine")
        apply_fn = getattr(patch_engine, "apply_staged", None) if patch_engine else None
    if apply_fn is None:
        return {"schema": SCHEMA_ID, "op_name": "create_view", "status": gate.STATUS_NOT_IMPLEMENTED,
                "exit_code": gate.EXIT_NOT_IMPLEMENTED, "reason": "patch_engine.apply_staged unavailable"}
    native_op = resolve_native_op("create_view", patch_ops_mod=patch_ops_mod)

    out_dir2 = os.path.join(out_dir, "step2_change")
    change_full_args = dict(change_args, name=name)
    patch2 = _build_patch("create_view", change_full_args, staged_after_1, out_dir2,
                          postconditions=[{"subject": "view_exists", "op": "exists", "value": name}])
    envelope2 = apply_fn(patch2, staged_after_1, out_dir2)
    if envelope2.get("status") != "ok":
        return {
            "schema": SCHEMA_ID, "op_name": "create_view", "native_op": native_op,
            "status": gate.STATUS_ERROR, "exit_code": gate.EXIT_ERROR,
            "reason": "mutation step failed: %s" % envelope2.get("reason"),
            "envelope_status": envelope2.get("status"),
        }
    orig2 = envelope2.get("original_unchanged") or {}
    if orig2 and orig2.get("unchanged") is False:
        return {
            "schema": SCHEMA_ID, "op_name": "create_view", "native_op": native_op,
            "status": gate.STATUS_ORIGINAL_MUTATED, "exit_code": gate.EXIT_ORIGINAL_MUTATED,
            "reason": "step 1's staged_output changed during step 2's apply -- "
                      "READ-ONLY invariant violated at the chain link",
            "original_unchanged": orig2,
        }

    pre_ir_ref = envelope2.get("pre_ir")
    post_ir_ref = envelope2.get("post_ir")
    if not pre_ir_ref or not post_ir_ref:
        return {
            "schema": SCHEMA_ID, "op_name": "create_view", "native_op": native_op,
            "status": gate.STATUS_ERROR, "exit_code": gate.EXIT_ERROR,
            "reason": "mutation step envelope missing pre_ir/post_ir",
        }
    pre_ir = _load_ir_maybe(pre_ir_ref)
    post_ir = _load_ir_maybe(post_ir_ref)
    pre_rec = _view_by_name(pre_ir, name)
    post_rec = _view_by_name(post_ir, name)

    result: Dict[str, Any] = {
        "schema": SCHEMA_ID, "op_name": "create_view", "native_op": native_op,
        "view_name": name, "pre_record": pre_rec, "post_record": post_rec, "run_dir": out_dir,
    }
    if pre_rec is None or post_rec is None:
        result.update(status=gate.STATUS_HOLLOW, exit_code=gate.EXIT_HOLLOW,
                      reason="view %r missing from pre_ir and/or post_ir" % name)
        return result

    requested = view_record_diff(
        {k: change_args[k] for k in VIEW_RECORD_FIELDS if k in change_args}, post_rec)
    all_changed = sorted(k for k in VIEW_RECORD_FIELDS if pre_rec.get(k) != post_rec.get(k))
    expected_changed = sorted(change_args.keys())
    result["changed_fields"] = all_changed
    if requested:
        result.update(status=gate.STATUS_HOLLOW, exit_code=gate.EXIT_HOLLOW,
                      reason="the requested change to %s was not detected on re-extraction "
                             "(invisible data)" % requested)
    elif all_changed != expected_changed:
        result.update(status=gate.STATUS_IRRECONSTRUCTIBLE, exit_code=gate.EXIT_IRRECONSTRUCTIBLE,
                      reason="expected exactly the changed field set %s, observed %s"
                             % (expected_changed, all_changed))
    else:
        result.update(status=gate.STATUS_OK, exit_code=gate.EXIT_OK)
    return result


VPORT_RECORD_FIELDS = ("lower_left", "upper_right", "center", "height", "width",
                       "target", "view_direction", "twist", "ucs_follow_mode",
                       "circle_sides", "grid_enabled", "snap_enabled",
                       "snap_angle", "ucs_per_viewport")


def _vport_by_name(ir: Dict[str, Any], name: str) -> Optional[Dict[str, Any]]:
    return _find_by_name_casefold((ir.get("symbol_tables") or {}).get("viewports"), name)


def expected_vport_record(args: Dict[str, Any]) -> Dict[str, Any]:
    return {k: args[k] for k in VPORT_RECORD_FIELDS if k in args}


vport_record_diff = layer_record_diff


def probe_vport_roundtrip(args: Dict[str, Any], dwg_path: str, out_dir: str, *,
                          apply_staged: Optional[Callable[[Dict[str, Any], str, str], Dict[str, Any]]] = None,
                          patch_ops_mod=None, cad_op_gate_mod=None) -> Dict[str, Any]:
    gate = cad_op_gate_mod if cad_op_gate_mod is not None else _import_optional("cad_op_gate")
    if gate is None:
        return {"schema": SCHEMA_ID, "op_name": "create_vport", "status": "error",
                "exit_code": 2, "reason": "cad_op_gate sibling module unavailable"}

    native_op = resolve_native_op("create_vport", patch_ops_mod=patch_ops_mod)
    if native_op is None:
        return {
            "schema": SCHEMA_ID, "op_name": "create_vport", "status": gate.STATUS_NOT_IMPLEMENTED,
            "exit_code": gate.EXIT_NOT_IMPLEMENTED,
            "reason": "create_vport has no live native write handler wired "
                      "(patch_ops.NATIVE_WRITE_OP_MAP)",
        }

    name = args.get("name")
    if not name:
        return {"schema": SCHEMA_ID, "op_name": "create_vport", "native_op": native_op,
                "status": gate.STATUS_ERROR, "exit_code": gate.EXIT_ERROR,
                "reason": "args['name'] is required"}

    apply_fn = apply_staged
    if apply_fn is None:
        patch_engine = _import_optional("patch_engine")
        apply_fn = getattr(patch_engine, "apply_staged", None) if patch_engine else None
    if apply_fn is None:
        return {
            "schema": SCHEMA_ID, "op_name": "create_vport", "native_op": native_op,
            "status": gate.STATUS_NOT_IMPLEMENTED, "exit_code": gate.EXIT_NOT_IMPLEMENTED,
            "reason": "patch_engine.apply_staged unavailable",
        }

    patch = _build_patch("create_vport", args, dwg_path, out_dir,
                         postconditions=[{"subject": "vport_exists", "op": "exists", "value": name}])
    envelope = apply_fn(patch, dwg_path, out_dir)
    env_status = envelope.get("status")
    if env_status != "ok":
        deferred_reasons = {"not_implemented", "unavailable"}
        exit_code = gate.EXIT_NOT_IMPLEMENTED if env_status in deferred_reasons else gate.EXIT_ERROR
        status = gate.STATUS_NOT_IMPLEMENTED if env_status in deferred_reasons else gate.STATUS_ERROR
        return {
            "schema": SCHEMA_ID, "op_name": "create_vport", "native_op": native_op,
            "status": status, "exit_code": exit_code,
            "reason": envelope.get("reason"), "envelope_status": env_status,
        }

    orig = envelope.get("original_unchanged") or {}
    if orig and orig.get("unchanged") is False:
        return {
            "schema": SCHEMA_ID, "op_name": "create_vport", "native_op": native_op,
            "status": gate.STATUS_ORIGINAL_MUTATED, "exit_code": gate.EXIT_ORIGINAL_MUTATED,
            "reason": "original DWG changed during the live apply -- READ-ONLY invariant violated",
            "original_unchanged": orig,
        }

    post_ir_ref = envelope.get("post_ir")
    if not post_ir_ref:
        return {
            "schema": SCHEMA_ID, "op_name": "create_vport", "native_op": native_op,
            "status": gate.STATUS_ERROR, "exit_code": gate.EXIT_ERROR,
            "reason": "apply_staged envelope reported ok but is missing post_ir",
        }
    post_ir = _load_ir_maybe(post_ir_ref)
    actual = _vport_by_name(post_ir, name)
    expected = expected_vport_record(args)
    diff = vport_record_diff(expected, actual)

    result: Dict[str, Any] = {
        "schema": SCHEMA_ID, "op_name": "create_vport", "native_op": native_op,
        "vport_name": name, "expected": expected, "actual": actual, "record_diff": diff,
        "original_unchanged": orig, "run_dir": out_dir,
        "staged_output": envelope.get("staged_output"),
    }
    if actual is None:
        result.update(status=gate.STATUS_HOLLOW, exit_code=gate.EXIT_HOLLOW,
                      reason="vport %r not found in symbol_tables.viewports[] after the write" % name)
    elif diff:
        result.update(status=gate.STATUS_FAIL, exit_code=gate.EXIT_FAIL,
                      reason="record-diff is non-zero: field(s) %s do not match what was written"
                             % diff)
    else:
        result.update(status=gate.STATUS_OK, exit_code=gate.EXIT_OK)
    return result


def probe_vport_mutation(name: str, baseline_args: Dict[str, Any], change_args: Dict[str, Any],
                         dwg_path: str, out_dir: str, *,
                         apply_staged: Optional[Callable[[Dict[str, Any], str, str], Dict[str, Any]]] = None,
                         patch_ops_mod=None, cad_op_gate_mod=None) -> Dict[str, Any]:
    gate = cad_op_gate_mod if cad_op_gate_mod is not None else _import_optional("cad_op_gate")
    if gate is None:
        return {"schema": SCHEMA_ID, "op_name": "create_vport", "status": "error",
                "exit_code": 2, "reason": "cad_op_gate sibling module unavailable"}

    out_dir1 = os.path.join(out_dir, "step1_baseline")
    step1 = probe_vport_roundtrip(dict(baseline_args, name=name), dwg_path, out_dir1,
                                  apply_staged=apply_staged, patch_ops_mod=patch_ops_mod,
                                  cad_op_gate_mod=gate)
    if step1["status"] != gate.STATUS_OK:
        step1["reason"] = "baseline step failed: %s" % step1.get("reason")
        return step1
    staged_after_1 = step1.get("staged_output")
    if not staged_after_1:
        return {"schema": SCHEMA_ID, "op_name": "create_vport", "status": gate.STATUS_ERROR,
                "exit_code": gate.EXIT_ERROR, "reason": "baseline step produced no staged_output"}

    apply_fn = apply_staged
    if apply_fn is None:
        patch_engine = _import_optional("patch_engine")
        apply_fn = getattr(patch_engine, "apply_staged", None) if patch_engine else None
    if apply_fn is None:
        return {"schema": SCHEMA_ID, "op_name": "create_vport", "status": gate.STATUS_NOT_IMPLEMENTED,
                "exit_code": gate.EXIT_NOT_IMPLEMENTED, "reason": "patch_engine.apply_staged unavailable"}
    native_op = resolve_native_op("create_vport", patch_ops_mod=patch_ops_mod)

    out_dir2 = os.path.join(out_dir, "step2_change")
    change_full_args = dict(change_args, name=name)
    patch2 = _build_patch("create_vport", change_full_args, staged_after_1, out_dir2,
                          postconditions=[{"subject": "vport_exists", "op": "exists", "value": name}])
    envelope2 = apply_fn(patch2, staged_after_1, out_dir2)
    if envelope2.get("status") != "ok":
        return {
            "schema": SCHEMA_ID, "op_name": "create_vport", "native_op": native_op,
            "status": gate.STATUS_ERROR, "exit_code": gate.EXIT_ERROR,
            "reason": "mutation step failed: %s" % envelope2.get("reason"),
            "envelope_status": envelope2.get("status"),
        }
    orig2 = envelope2.get("original_unchanged") or {}
    if orig2 and orig2.get("unchanged") is False:
        return {
            "schema": SCHEMA_ID, "op_name": "create_vport", "native_op": native_op,
            "status": gate.STATUS_ORIGINAL_MUTATED, "exit_code": gate.EXIT_ORIGINAL_MUTATED,
            "reason": "step 1's staged_output changed during step 2's apply -- "
                      "READ-ONLY invariant violated at the chain link",
            "original_unchanged": orig2,
        }

    pre_ir_ref = envelope2.get("pre_ir")
    post_ir_ref = envelope2.get("post_ir")
    if not pre_ir_ref or not post_ir_ref:
        return {
            "schema": SCHEMA_ID, "op_name": "create_vport", "native_op": native_op,
            "status": gate.STATUS_ERROR, "exit_code": gate.EXIT_ERROR,
            "reason": "mutation step envelope missing pre_ir/post_ir",
        }
    pre_ir = _load_ir_maybe(pre_ir_ref)
    post_ir = _load_ir_maybe(post_ir_ref)
    pre_rec = _vport_by_name(pre_ir, name)
    post_rec = _vport_by_name(post_ir, name)

    result: Dict[str, Any] = {
        "schema": SCHEMA_ID, "op_name": "create_vport", "native_op": native_op,
        "vport_name": name, "pre_record": pre_rec, "post_record": post_rec, "run_dir": out_dir,
    }
    if pre_rec is None or post_rec is None:
        result.update(status=gate.STATUS_HOLLOW, exit_code=gate.EXIT_HOLLOW,
                      reason="vport %r missing from pre_ir and/or post_ir" % name)
        return result

    requested = vport_record_diff(
        {k: change_args[k] for k in VPORT_RECORD_FIELDS if k in change_args}, post_rec)
    all_changed = sorted(k for k in VPORT_RECORD_FIELDS if pre_rec.get(k) != post_rec.get(k))
    expected_changed = sorted(change_args.keys())
    result["changed_fields"] = all_changed
    if requested:
        result.update(status=gate.STATUS_HOLLOW, exit_code=gate.EXIT_HOLLOW,
                      reason="the requested change to %s was not detected on re-extraction "
                             "(invisible data)" % requested)
    elif all_changed != expected_changed:
        result.update(status=gate.STATUS_IRRECONSTRUCTIBLE, exit_code=gate.EXIT_IRRECONSTRUCTIBLE,
                      reason="expected exactly the changed field set %s, observed %s"
                             % (expected_changed, all_changed))
    else:
        result.update(status=gate.STATUS_OK, exit_code=gate.EXIT_OK)
    return result


LINETYPE_RECORD_FIELDS = ("description", "dash_lengths")


def _linetype_by_name(ir: Dict[str, Any], name: str) -> Optional[Dict[str, Any]]:
    return _find_by_name_casefold((ir.get("symbol_tables") or {}).get("linetypes"), name)


def expected_linetype_record(args: Dict[str, Any]) -> Dict[str, Any]:
    return {k: args[k] for k in LINETYPE_RECORD_FIELDS if k in args}


linetype_record_diff = layer_record_diff


def probe_linetype_roundtrip(args: Dict[str, Any], dwg_path: str, out_dir: str, *,
                             apply_staged: Optional[Callable[[Dict[str, Any], str, str], Dict[str, Any]]] = None,
                             patch_ops_mod=None, cad_op_gate_mod=None) -> Dict[str, Any]:
    gate = cad_op_gate_mod if cad_op_gate_mod is not None else _import_optional("cad_op_gate")
    if gate is None:
        return {"schema": SCHEMA_ID, "op_name": "create_linetype", "status": "error",
                "exit_code": 2, "reason": "cad_op_gate sibling module unavailable"}

    native_op = resolve_native_op("create_linetype", patch_ops_mod=patch_ops_mod)
    if native_op is None:
        return {
            "schema": SCHEMA_ID, "op_name": "create_linetype", "status": gate.STATUS_NOT_IMPLEMENTED,
            "exit_code": gate.EXIT_NOT_IMPLEMENTED,
            "reason": "create_linetype has no live native write handler wired "
                      "(patch_ops.NATIVE_WRITE_OP_MAP)",
        }

    name = args.get("name")
    if not name:
        return {"schema": SCHEMA_ID, "op_name": "create_linetype", "native_op": native_op,
                "status": gate.STATUS_ERROR, "exit_code": gate.EXIT_ERROR,
                "reason": "args['name'] is required"}

    apply_fn = apply_staged
    if apply_fn is None:
        patch_engine = _import_optional("patch_engine")
        apply_fn = getattr(patch_engine, "apply_staged", None) if patch_engine else None
    if apply_fn is None:
        return {
            "schema": SCHEMA_ID, "op_name": "create_linetype", "native_op": native_op,
            "status": gate.STATUS_NOT_IMPLEMENTED, "exit_code": gate.EXIT_NOT_IMPLEMENTED,
            "reason": "patch_engine.apply_staged unavailable",
        }

    patch = _build_patch("create_linetype", args, dwg_path, out_dir,
                         postconditions=[{"subject": "linetype_exists", "op": "exists", "value": name}])
    envelope = apply_fn(patch, dwg_path, out_dir)
    env_status = envelope.get("status")
    if env_status != "ok":
        deferred_reasons = {"not_implemented", "unavailable"}
        exit_code = gate.EXIT_NOT_IMPLEMENTED if env_status in deferred_reasons else gate.EXIT_ERROR
        status = gate.STATUS_NOT_IMPLEMENTED if env_status in deferred_reasons else gate.STATUS_ERROR
        return {
            "schema": SCHEMA_ID, "op_name": "create_linetype", "native_op": native_op,
            "status": status, "exit_code": exit_code,
            "reason": envelope.get("reason"), "envelope_status": env_status,
        }

    orig = envelope.get("original_unchanged") or {}
    if orig and orig.get("unchanged") is False:
        return {
            "schema": SCHEMA_ID, "op_name": "create_linetype", "native_op": native_op,
            "status": gate.STATUS_ORIGINAL_MUTATED, "exit_code": gate.EXIT_ORIGINAL_MUTATED,
            "reason": "original DWG changed during the live apply -- READ-ONLY invariant violated",
            "original_unchanged": orig,
        }

    post_ir_ref = envelope.get("post_ir")
    if not post_ir_ref:
        return {
            "schema": SCHEMA_ID, "op_name": "create_linetype", "native_op": native_op,
            "status": gate.STATUS_ERROR, "exit_code": gate.EXIT_ERROR,
            "reason": "apply_staged envelope reported ok but is missing post_ir",
        }
    post_ir = _load_ir_maybe(post_ir_ref)
    actual = _linetype_by_name(post_ir, name)
    expected = expected_linetype_record(args)
    diff = linetype_record_diff(expected, actual)

    result: Dict[str, Any] = {
        "schema": SCHEMA_ID, "op_name": "create_linetype", "native_op": native_op,
        "linetype_name": name, "expected": expected, "actual": actual, "record_diff": diff,
        "original_unchanged": orig, "run_dir": out_dir,
        "staged_output": envelope.get("staged_output"),
    }
    if actual is None:
        result.update(status=gate.STATUS_HOLLOW, exit_code=gate.EXIT_HOLLOW,
                      reason="linetype %r not found in symbol_tables.linetypes[] after the write" % name)
    elif diff:
        result.update(status=gate.STATUS_FAIL, exit_code=gate.EXIT_FAIL,
                      reason="record-diff is non-zero: field(s) %s do not match what was written"
                             % diff)
    else:
        result.update(status=gate.STATUS_OK, exit_code=gate.EXIT_OK)
    return result


def probe_linetype_mutation(name: str, baseline_args: Dict[str, Any], change_args: Dict[str, Any],
                            dwg_path: str, out_dir: str, *,
                            apply_staged: Optional[Callable[[Dict[str, Any], str, str], Dict[str, Any]]] = None,
                            patch_ops_mod=None, cad_op_gate_mod=None) -> Dict[str, Any]:
    gate = cad_op_gate_mod if cad_op_gate_mod is not None else _import_optional("cad_op_gate")
    if gate is None:
        return {"schema": SCHEMA_ID, "op_name": "create_linetype", "status": "error",
                "exit_code": 2, "reason": "cad_op_gate sibling module unavailable"}

    out_dir1 = os.path.join(out_dir, "step1_baseline")
    step1 = probe_linetype_roundtrip(dict(baseline_args, name=name), dwg_path, out_dir1,
                                     apply_staged=apply_staged, patch_ops_mod=patch_ops_mod,
                                     cad_op_gate_mod=gate)
    if step1["status"] != gate.STATUS_OK:
        step1["reason"] = "baseline step failed: %s" % step1.get("reason")
        return step1
    staged_after_1 = step1.get("staged_output")
    if not staged_after_1:
        return {"schema": SCHEMA_ID, "op_name": "create_linetype", "status": gate.STATUS_ERROR,
                "exit_code": gate.EXIT_ERROR, "reason": "baseline step produced no staged_output"}

    apply_fn = apply_staged
    if apply_fn is None:
        patch_engine = _import_optional("patch_engine")
        apply_fn = getattr(patch_engine, "apply_staged", None) if patch_engine else None
    if apply_fn is None:
        return {"schema": SCHEMA_ID, "op_name": "create_linetype", "status": gate.STATUS_NOT_IMPLEMENTED,
                "exit_code": gate.EXIT_NOT_IMPLEMENTED, "reason": "patch_engine.apply_staged unavailable"}
    native_op = resolve_native_op("create_linetype", patch_ops_mod=patch_ops_mod)

    out_dir2 = os.path.join(out_dir, "step2_change")
    change_full_args = dict(change_args, name=name)
    patch2 = _build_patch("create_linetype", change_full_args, staged_after_1, out_dir2,
                          postconditions=[{"subject": "linetype_exists", "op": "exists", "value": name}])
    envelope2 = apply_fn(patch2, staged_after_1, out_dir2)
    if envelope2.get("status") != "ok":
        return {
            "schema": SCHEMA_ID, "op_name": "create_linetype", "native_op": native_op,
            "status": gate.STATUS_ERROR, "exit_code": gate.EXIT_ERROR,
            "reason": "mutation step failed: %s" % envelope2.get("reason"),
            "envelope_status": envelope2.get("status"),
        }
    orig2 = envelope2.get("original_unchanged") or {}
    if orig2 and orig2.get("unchanged") is False:
        return {
            "schema": SCHEMA_ID, "op_name": "create_linetype", "native_op": native_op,
            "status": gate.STATUS_ORIGINAL_MUTATED, "exit_code": gate.EXIT_ORIGINAL_MUTATED,
            "reason": "step 1's staged_output changed during step 2's apply -- "
                      "READ-ONLY invariant violated at the chain link",
            "original_unchanged": orig2,
        }

    pre_ir_ref = envelope2.get("pre_ir")
    post_ir_ref = envelope2.get("post_ir")
    if not pre_ir_ref or not post_ir_ref:
        return {
            "schema": SCHEMA_ID, "op_name": "create_linetype", "native_op": native_op,
            "status": gate.STATUS_ERROR, "exit_code": gate.EXIT_ERROR,
            "reason": "mutation step envelope missing pre_ir/post_ir",
        }
    pre_ir = _load_ir_maybe(pre_ir_ref)
    post_ir = _load_ir_maybe(post_ir_ref)
    pre_rec = _linetype_by_name(pre_ir, name)
    post_rec = _linetype_by_name(post_ir, name)

    result: Dict[str, Any] = {
        "schema": SCHEMA_ID, "op_name": "create_linetype", "native_op": native_op,
        "linetype_name": name, "pre_record": pre_rec, "post_record": post_rec, "run_dir": out_dir,
    }
    if pre_rec is None or post_rec is None:
        result.update(status=gate.STATUS_HOLLOW, exit_code=gate.EXIT_HOLLOW,
                      reason="linetype %r missing from pre_ir and/or post_ir" % name)
        return result

    requested = linetype_record_diff(
        {k: change_args[k] for k in LINETYPE_RECORD_FIELDS if k in change_args}, post_rec)
    all_changed = sorted(k for k in LINETYPE_RECORD_FIELDS if pre_rec.get(k) != post_rec.get(k))
    expected_changed = sorted(change_args.keys())
    result["changed_fields"] = all_changed
    if requested:
        result.update(status=gate.STATUS_HOLLOW, exit_code=gate.EXIT_HOLLOW,
                      reason="the requested change to %s was not detected on re-extraction "
                             "(invisible data)" % requested)
    elif all_changed != expected_changed:
        result.update(status=gate.STATUS_IRRECONSTRUCTIBLE, exit_code=gate.EXIT_IRRECONSTRUCTIBLE,
                      reason="expected exactly the changed field set %s, observed %s"
                             % (expected_changed, all_changed))
    else:
        result.update(status=gate.STATUS_OK, exit_code=gate.EXIT_OK)
    return result


TEXTSTYLE_RECORD_FIELDS = ("font_file", "big_font_file", "height",
                           "width_factor", "oblique_angle", "is_shape_file", "is_vertical")


def _textstyle_by_name(ir: Dict[str, Any], name: str) -> Optional[Dict[str, Any]]:
    return _find_by_name_casefold((ir.get("symbol_tables") or {}).get("text_styles"), name)


def expected_textstyle_record(args: Dict[str, Any]) -> Dict[str, Any]:
    return {k: args[k] for k in TEXTSTYLE_RECORD_FIELDS if k in args}


textstyle_record_diff = layer_record_diff


def probe_textstyle_roundtrip(args: Dict[str, Any], dwg_path: str, out_dir: str, *,
                              apply_staged: Optional[Callable[[Dict[str, Any], str, str], Dict[str, Any]]] = None,
                              patch_ops_mod=None, cad_op_gate_mod=None) -> Dict[str, Any]:
    gate = cad_op_gate_mod if cad_op_gate_mod is not None else _import_optional("cad_op_gate")
    if gate is None:
        return {"schema": SCHEMA_ID, "op_name": "create_textstyle", "status": "error",
                "exit_code": 2, "reason": "cad_op_gate sibling module unavailable"}

    native_op = resolve_native_op("create_textstyle", patch_ops_mod=patch_ops_mod)
    if native_op is None:
        return {
            "schema": SCHEMA_ID, "op_name": "create_textstyle", "status": gate.STATUS_NOT_IMPLEMENTED,
            "exit_code": gate.EXIT_NOT_IMPLEMENTED,
            "reason": "create_textstyle has no live native write handler wired "
                      "(patch_ops.NATIVE_WRITE_OP_MAP)",
        }

    name = args.get("name")
    if not name:
        return {"schema": SCHEMA_ID, "op_name": "create_textstyle", "native_op": native_op,
                "status": gate.STATUS_ERROR, "exit_code": gate.EXIT_ERROR,
                "reason": "args['name'] is required"}

    apply_fn = apply_staged
    if apply_fn is None:
        patch_engine = _import_optional("patch_engine")
        apply_fn = getattr(patch_engine, "apply_staged", None) if patch_engine else None
    if apply_fn is None:
        return {
            "schema": SCHEMA_ID, "op_name": "create_textstyle", "native_op": native_op,
            "status": gate.STATUS_NOT_IMPLEMENTED, "exit_code": gate.EXIT_NOT_IMPLEMENTED,
            "reason": "patch_engine.apply_staged unavailable",
        }

    patch = _build_patch("create_textstyle", args, dwg_path, out_dir,
                         postconditions=[{"subject": "textstyle_exists", "op": "exists", "value": name}])
    envelope = apply_fn(patch, dwg_path, out_dir)
    env_status = envelope.get("status")
    if env_status != "ok":
        deferred_reasons = {"not_implemented", "unavailable"}
        exit_code = gate.EXIT_NOT_IMPLEMENTED if env_status in deferred_reasons else gate.EXIT_ERROR
        status = gate.STATUS_NOT_IMPLEMENTED if env_status in deferred_reasons else gate.STATUS_ERROR
        return {
            "schema": SCHEMA_ID, "op_name": "create_textstyle", "native_op": native_op,
            "status": status, "exit_code": exit_code,
            "reason": envelope.get("reason"), "envelope_status": env_status,
        }

    orig = envelope.get("original_unchanged") or {}
    if orig and orig.get("unchanged") is False:
        return {
            "schema": SCHEMA_ID, "op_name": "create_textstyle", "native_op": native_op,
            "status": gate.STATUS_ORIGINAL_MUTATED, "exit_code": gate.EXIT_ORIGINAL_MUTATED,
            "reason": "original DWG changed during the live apply -- READ-ONLY invariant violated",
            "original_unchanged": orig,
        }

    post_ir_ref = envelope.get("post_ir")
    if not post_ir_ref:
        return {
            "schema": SCHEMA_ID, "op_name": "create_textstyle", "native_op": native_op,
            "status": gate.STATUS_ERROR, "exit_code": gate.EXIT_ERROR,
            "reason": "apply_staged envelope reported ok but is missing post_ir",
        }
    post_ir = _load_ir_maybe(post_ir_ref)
    actual = _textstyle_by_name(post_ir, name)
    expected = expected_textstyle_record(args)
    diff = textstyle_record_diff(expected, actual)

    result: Dict[str, Any] = {
        "schema": SCHEMA_ID, "op_name": "create_textstyle", "native_op": native_op,
        "textstyle_name": name, "expected": expected, "actual": actual, "record_diff": diff,
        "original_unchanged": orig, "run_dir": out_dir,
        "staged_output": envelope.get("staged_output"),
    }
    if actual is None:
        result.update(status=gate.STATUS_HOLLOW, exit_code=gate.EXIT_HOLLOW,
                      reason="textstyle %r not found in symbol_tables.text_styles[] after the write" % name)
    elif diff:
        result.update(status=gate.STATUS_FAIL, exit_code=gate.EXIT_FAIL,
                      reason="record-diff is non-zero: field(s) %s do not match what was written"
                             % diff)
    else:
        result.update(status=gate.STATUS_OK, exit_code=gate.EXIT_OK)
    return result


def probe_textstyle_mutation(name: str, baseline_args: Dict[str, Any], change_args: Dict[str, Any],
                             dwg_path: str, out_dir: str, *,
                             apply_staged: Optional[Callable[[Dict[str, Any], str, str], Dict[str, Any]]] = None,
                             patch_ops_mod=None, cad_op_gate_mod=None) -> Dict[str, Any]:
    gate = cad_op_gate_mod if cad_op_gate_mod is not None else _import_optional("cad_op_gate")
    if gate is None:
        return {"schema": SCHEMA_ID, "op_name": "create_textstyle", "status": "error",
                "exit_code": 2, "reason": "cad_op_gate sibling module unavailable"}

    out_dir1 = os.path.join(out_dir, "step1_baseline")
    step1 = probe_textstyle_roundtrip(dict(baseline_args, name=name), dwg_path, out_dir1,
                                      apply_staged=apply_staged, patch_ops_mod=patch_ops_mod,
                                      cad_op_gate_mod=gate)
    if step1["status"] != gate.STATUS_OK:
        step1["reason"] = "baseline step failed: %s" % step1.get("reason")
        return step1
    staged_after_1 = step1.get("staged_output")
    if not staged_after_1:
        return {"schema": SCHEMA_ID, "op_name": "create_textstyle", "status": gate.STATUS_ERROR,
                "exit_code": gate.EXIT_ERROR, "reason": "baseline step produced no staged_output"}

    apply_fn = apply_staged
    if apply_fn is None:
        patch_engine = _import_optional("patch_engine")
        apply_fn = getattr(patch_engine, "apply_staged", None) if patch_engine else None
    if apply_fn is None:
        return {"schema": SCHEMA_ID, "op_name": "create_textstyle", "status": gate.STATUS_NOT_IMPLEMENTED,
                "exit_code": gate.EXIT_NOT_IMPLEMENTED, "reason": "patch_engine.apply_staged unavailable"}
    native_op = resolve_native_op("create_textstyle", patch_ops_mod=patch_ops_mod)

    out_dir2 = os.path.join(out_dir, "step2_change")
    change_full_args = dict(change_args, name=name)
    patch2 = _build_patch("create_textstyle", change_full_args, staged_after_1, out_dir2,
                          postconditions=[{"subject": "textstyle_exists", "op": "exists", "value": name}])
    envelope2 = apply_fn(patch2, staged_after_1, out_dir2)
    if envelope2.get("status") != "ok":
        return {
            "schema": SCHEMA_ID, "op_name": "create_textstyle", "native_op": native_op,
            "status": gate.STATUS_ERROR, "exit_code": gate.EXIT_ERROR,
            "reason": "mutation step failed: %s" % envelope2.get("reason"),
            "envelope_status": envelope2.get("status"),
        }
    orig2 = envelope2.get("original_unchanged") or {}
    if orig2 and orig2.get("unchanged") is False:
        return {
            "schema": SCHEMA_ID, "op_name": "create_textstyle", "native_op": native_op,
            "status": gate.STATUS_ORIGINAL_MUTATED, "exit_code": gate.EXIT_ORIGINAL_MUTATED,
            "reason": "step 1's staged_output changed during step 2's apply -- "
                      "READ-ONLY invariant violated at the chain link",
            "original_unchanged": orig2,
        }

    pre_ir_ref = envelope2.get("pre_ir")
    post_ir_ref = envelope2.get("post_ir")
    if not pre_ir_ref or not post_ir_ref:
        return {
            "schema": SCHEMA_ID, "op_name": "create_textstyle", "native_op": native_op,
            "status": gate.STATUS_ERROR, "exit_code": gate.EXIT_ERROR,
            "reason": "mutation step envelope missing pre_ir/post_ir",
        }
    pre_ir = _load_ir_maybe(pre_ir_ref)
    post_ir = _load_ir_maybe(post_ir_ref)
    pre_rec = _textstyle_by_name(pre_ir, name)
    post_rec = _textstyle_by_name(post_ir, name)

    result: Dict[str, Any] = {
        "schema": SCHEMA_ID, "op_name": "create_textstyle", "native_op": native_op,
        "textstyle_name": name, "pre_record": pre_rec, "post_record": post_rec, "run_dir": out_dir,
    }
    if pre_rec is None or post_rec is None:
        result.update(status=gate.STATUS_HOLLOW, exit_code=gate.EXIT_HOLLOW,
                      reason="textstyle %r missing from pre_ir and/or post_ir" % name)
        return result

    requested = textstyle_record_diff(
        {k: change_args[k] for k in TEXTSTYLE_RECORD_FIELDS if k in change_args}, post_rec)
    all_changed = sorted(k for k in TEXTSTYLE_RECORD_FIELDS if pre_rec.get(k) != post_rec.get(k))
    expected_changed = sorted(change_args.keys())
    result["changed_fields"] = all_changed
    if requested:
        result.update(status=gate.STATUS_HOLLOW, exit_code=gate.EXIT_HOLLOW,
                      reason="the requested change to %s was not detected on re-extraction "
                             "(invisible data)" % requested)
    elif all_changed != expected_changed:
        result.update(status=gate.STATUS_IRRECONSTRUCTIBLE, exit_code=gate.EXIT_IRRECONSTRUCTIBLE,
                      reason="expected exactly the changed field set %s, observed %s"
                             % (expected_changed, all_changed))
    else:
        result.update(status=gate.STATUS_OK, exit_code=gate.EXIT_OK)
    return result


def expected_xdata_items(values: List[Dict[str, Any]]) -> List[Dict[str, Any]]:
    return [{"code": item["code"], "value": item["value"]} for item in values]


def probe_entity_xdata_roundtrip(app_name: str, values: List[Dict[str, Any]],
                                 dwg_path: str, out_dir: str, *,
                                 create_args: Optional[Dict[str, Any]] = None,
                                 patch_engine_mod=None) -> Dict[str, Any]:
    op_name = "set_entity_xdata_by_handle"
    pe = patch_engine_mod if patch_engine_mod is not None else _import_optional("patch_engine")
    if pe is None or not hasattr(pe, "apply_staged"):
        return {"schema": SCHEMA_ID, "op_name": op_name, "status": "not_implemented",
                "exit_code": 3, "reason": "patch_engine.apply_staged unavailable"}

    line_args = create_args or {"start": [0.0, 0.0, 0.0], "end": [10.0, 0.0, 0.0], "layer": "0"}
    step1_dir = os.path.join(out_dir, "step1_create_line")
    patch1 = _build_patch("create_line", line_args, dwg_path, step1_dir)
    env1 = pe.apply_staged(patch1, dwg_path, step1_dir)
    if env1.get("status") != "ok":
        return {"schema": SCHEMA_ID, "op_name": op_name, "status": env1.get("status"),
                "exit_code": 2, "reason": "step1 create_line failed: %s" % env1.get("reason"),
                "step1_envelope": env1}

    pre_ir1 = _load_ir_maybe(env1.get("pre_ir"))
    post_ir1 = _load_ir_maybe(env1.get("post_ir"))
    added_entities = added_entities_ir(pre_ir1, post_ir1).get("entities") or []
    if len(added_entities) != 1 or not added_entities[0].get("handle"):
        return {"schema": SCHEMA_ID, "op_name": op_name, "status": "error", "exit_code": 2,
                "reason": "step1 did not yield exactly one new handle-bearing entity: %r"
                          % added_entities}
    target_handle = added_entities[0]["handle"]
    staged_output1 = os.path.join(step1_dir, "staged_output.dwg")

    step2_dir = os.path.join(out_dir, "step2_set_xdata")
    xdata_args = {"handle": target_handle, "app_name": app_name, "values": values}
    patch2 = _build_patch(op_name, xdata_args, staged_output1, step2_dir,
                          postconditions=[{"subject": "entity_count", "op": "delta_eq", "value": 0}])
    env2 = pe.apply_staged(patch2, staged_output1, step2_dir)
    if env2.get("status") != "ok":
        return {"schema": SCHEMA_ID, "op_name": op_name, "status": env2.get("status"),
                "exit_code": 2, "reason": "step2 %s failed: %s" % (op_name, env2.get("reason")),
                "target_handle": target_handle, "step2_envelope": env2}

    post_ir2 = _load_ir_maybe(env2.get("post_ir"))
    by_handle2 = {e.get("handle"): e for e in (post_ir2.get("entities") or []) if isinstance(e, dict)}
    final_entity = by_handle2.get(target_handle)
    if final_entity is None:
        return {"schema": SCHEMA_ID, "op_name": op_name, "status": "error", "exit_code": 2,
                "reason": "target handle %r not found in post-step2 IR" % target_handle,
                "target_handle": target_handle}

    actual_blocks = final_entity.get("xdata") or []
    actual_app_block = next((b for b in actual_blocks if b.get("app") == app_name), None)
    actual_items = [{"code": it["code"], "value": it["value"]}
                   for it in rows_of(actual_app_block or {})]
    expected_items = expected_xdata_items(values)
    diff_ok = (actual_items == expected_items)

    return {
        "schema": SCHEMA_ID, "op_name": op_name, "native_op": "modify.entity.xdata",
        "status": "ok" if diff_ok else "fail", "exit_code": 0 if diff_ok else 1,
        "target_handle": target_handle, "app_name": app_name,
        "expected_items": expected_items, "actual_items": actual_items,
        "record_diff": [] if diff_ok else [{"expected": expected_items, "actual": actual_items}],
        "original_unchanged_step1": env1.get("original_unchanged"),
        "original_unchanged_step2": env2.get("original_unchanged"),
        "run_dir": out_dir,
    }


def _fake_apply_staged_ok(op_name: str, entity: Dict[str, Any]):
    def _fn(patch, dwg_path, out_dir):
        pre_ir = {"schema": IR_SCHEMA_ID, "entities": []}
        post_entity = dict(entity)
        post_entity.setdefault("handle", "9F1")
        post_ir = {"schema": IR_SCHEMA_ID, "entities": [post_entity]}
        return {
            "status": "ok",
            "original_unchanged": {"unchanged": True},
            "pre_ir": pre_ir, "post_ir": post_ir,
        }
    return _fn


def _selftest() -> int:
    print("== op_roundtrip_probe self-demo (injected apply_staged, no live runtime) ==")

    matching_entity = {
        "handle": "9F1", "dxf_name": "LINE", "layer": "DIM",
        "geometry": {"kind": "line", "start": [0.0, 0.0, 0.0], "end": [100.0, 0.0, 0.0]},
    }
    r_ok = probe_roundtrip(
        "create_line", {"start": [0, 0, 0], "end": [100, 0, 0], "layer": "DIM"},
        "fake.dwg", "fake_out",
        apply_staged=_fake_apply_staged_ok("create_line", matching_entity))
    print("matching roundtrip  : status=%s exit=%d (expect ok/0)" % (r_ok["status"], r_ok["exit_code"]))

    shifted_entity = {
        "handle": "9F1", "dxf_name": "LINE", "layer": "DIM",
        "geometry": {"kind": "line", "start": [0.0, 0.0, 0.0], "end": [100.0, 5.0, 0.0]},
    }
    r_shifted = probe_roundtrip(
        "create_line", {"start": [0, 0, 0], "end": [100, 0, 0], "layer": "DIM"},
        "fake.dwg", "fake_out",
        apply_staged=_fake_apply_staged_ok("create_line", shifted_entity))
    print("shifted roundtrip   : status=%s exit=%d (expect fail/1)"
         % (r_shifted["status"], r_shifted["exit_code"]))

    r_not_wired = probe_roundtrip(
        "create_arc", {}, "fake.dwg", "fake_out",
        apply_staged=_fake_apply_staged_ok("create_arc", matching_entity))
    print("not-wired op        : status=%s exit=%d (expect not_implemented/3)"
         % (r_not_wired["status"], r_not_wired["exit_code"]))

    passed = (r_ok["exit_code"] == 0 and r_shifted["exit_code"] == 1 and r_not_wired["exit_code"] == 3)
    print("RESULT              : %s" % ("PASS" if passed else "FAIL"))
    return 0 if passed else 1


ATTDEF_RECORD_FIELDS = ("prompt", "text", "height", "position", "constant",
                        "invisible", "verifiable", "preset")

ATTRIBUTE_RECORD_FIELDS = ("value",)


def _tagged_record_diff(expected: List[Dict[str, Any]], actual: List[Dict[str, Any]],
                        fields: tuple) -> Dict[str, List[str]]:
    actual_by_tag = {a.get("tag"): a for a in actual if isinstance(a, dict) and a.get("tag")}
    diffs: Dict[str, List[str]] = {}
    for exp in expected:
        tag = exp.get("tag")
        act = actual_by_tag.get(tag)
        if act is None:
            diffs[tag] = ["__missing__"]
            continue
        bad = sorted(f for f in fields if f in exp and exp.get(f) != act.get(f))
        if bad:
            diffs[tag] = bad
    return diffs


def _block_definition_by_name(ir: Dict[str, Any], name: str) -> Optional[Dict[str, Any]]:
    return _find_by_name_casefold(ir.get("block_definitions"), name)


def probe_insert_attributes_roundtrip(
        dwg_path: str, out_dir: str, *,
        block_name: str = "AUTOCAD_MCP_ATTR_BLOCK",
        attdefs: Optional[List[Dict[str, Any]]] = None,
        attributes: Optional[List[Dict[str, Any]]] = None,
        insert_position=(50.0, 25.0, 0.0), insert_scale=(2.0, 2.0, 1.0),
        insert_rotation: float = 0.7853981633974483,
        apply_staged: Optional[Callable[[Dict[str, Any], str, str], Dict[str, Any]]] = None,
        patch_ops_mod=None, cad_op_gate_mod=None) -> Dict[str, Any]:
    gate = cad_op_gate_mod if cad_op_gate_mod is not None else _import_optional("cad_op_gate")
    if gate is None:
        return {"schema": SCHEMA_ID, "op_name": "insert_attributes", "status": "error",
                "exit_code": 2, "reason": "cad_op_gate sibling module unavailable"}

    if attdefs is None:
        attdefs = [
            {"tag": "PART_NO", "prompt": "Enter part number", "text": "PN-0000",
             "height": 2.5, "position": [0.0, 0.0, 0.0]},
            {"tag": "부품명", "prompt": "부품명을 입력하세요", "text": "기본부품",
             "height": 3.0, "position": [0.0, -5.0, 0.0], "invisible": True},
        ]
    if attributes is None:
        attributes = [
            {"tag": attdefs[0]["tag"], "value": "BRK-2048"},
            {"tag": attdefs[1]["tag"], "value": "브라켓-A"},
        ]

    patch_ops = patch_ops_mod if patch_ops_mod is not None else _import_optional("patch_ops")
    if patch_ops is None:
        return {"schema": SCHEMA_ID, "op_name": "insert_attributes",
                "status": gate.STATUS_NOT_IMPLEMENTED, "exit_code": gate.EXIT_NOT_IMPLEMENTED,
                "reason": "patch_ops sibling module unavailable"}
    for needed in ("create_block_simple", "create_attribdef", "create_blockref"):
        if resolve_native_op(needed, patch_ops_mod=patch_ops) is None:
            return {
                "schema": SCHEMA_ID, "op_name": "insert_attributes",
                "status": gate.STATUS_NOT_IMPLEMENTED, "exit_code": gate.EXIT_NOT_IMPLEMENTED,
                "reason": "op_name %r has no live native write handler wired "
                          "(patch_ops.NATIVE_WRITE_OP_MAP)" % needed,
            }

    apply_fn = apply_staged
    if apply_fn is None:
        patch_engine = _import_optional("patch_engine")
        apply_fn = getattr(patch_engine, "apply_staged", None) if patch_engine else None
    if apply_fn is None:
        return {"schema": SCHEMA_ID, "op_name": "insert_attributes",
                "status": gate.STATUS_NOT_IMPLEMENTED, "exit_code": gate.EXIT_NOT_IMPLEMENTED,
                "reason": "patch_engine.apply_staged unavailable"}

    operations = [
        {"step_id": "s1", "operation": "create_block_simple", "args": {"name": block_name}},
    ]
    for i, ad in enumerate(attdefs):
        args = dict(ad)
        args["block"] = block_name
        if "position" in args:
            px, py, pz = args["position"]
            args["position"] = {"x": px, "y": py, "z": pz}
        operations.append({"step_id": "s%d" % (i + 2), "operation": "create_attribdef", "args": args})
    ix, iy, iz = insert_position
    sx, sy, sz = insert_scale
    operations.append({
        "step_id": "s%d" % (len(attdefs) + 2), "operation": "create_blockref",
        "args": {"block_name": block_name,
                 "position": {"x": ix, "y": iy, "z": iz},
                 "scale": {"x": sx, "y": sy, "z": sz},
                 "rotation": insert_rotation,
                 "attributes": attributes},
    })
    patch = {
        "schema": "autocad_mcp.cad_patch.v1",
        "patch_id": "op_roundtrip_probe/insert_attributes",
        "target_dwg": {
            "original_path": os.path.abspath(dwg_path),
            "staged_path": os.path.join(out_dir, "staged_input.dwg"),
        },
        "operations": operations,
        "postconditions": [
            {"subject": "entity_count", "op": "delta_eq", "value": 1},
        ],
        "policy": {"staged_copy": True, "write_mode": "write_copy"},
    }
    envelope = apply_fn(patch, dwg_path, out_dir)
    env_status = envelope.get("status")
    if env_status != "ok":
        deferred_reasons = {"not_implemented", "unavailable"}
        exit_code = gate.EXIT_NOT_IMPLEMENTED if env_status in deferred_reasons else gate.EXIT_ERROR
        status = gate.STATUS_NOT_IMPLEMENTED if env_status in deferred_reasons else gate.STATUS_ERROR
        return {
            "schema": SCHEMA_ID, "op_name": "insert_attributes",
            "status": status, "exit_code": exit_code,
            "reason": envelope.get("reason"), "envelope_status": env_status,
        }

    orig = envelope.get("original_unchanged") or {}
    if orig and orig.get("unchanged") is False:
        return {
            "schema": SCHEMA_ID, "op_name": "insert_attributes",
            "status": gate.STATUS_ORIGINAL_MUTATED, "exit_code": gate.EXIT_ORIGINAL_MUTATED,
            "reason": "original DWG changed during the live apply -- READ-ONLY invariant violated",
            "original_unchanged": orig,
        }

    post_ir_ref = envelope.get("post_ir")
    if not post_ir_ref:
        return {"schema": SCHEMA_ID, "op_name": "insert_attributes",
                "status": gate.STATUS_ERROR, "exit_code": gate.EXIT_ERROR,
                "reason": "apply_staged envelope reported ok but is missing post_ir"}
    post_ir = _load_ir_maybe(post_ir_ref)

    block_def = _block_definition_by_name(post_ir, block_name)
    def_entities = (block_def or {}).get("def_entities") or []
    expected_attdefs = [
        {"tag": ad["tag"], "prompt": ad.get("prompt", ""), "text": ad.get("text", ""),
         "height": ad.get("height", 1.0), "position": list(ad.get("position", [0.0, 0.0, 0.0])),
         "constant": bool(ad.get("constant", False)),
         "invisible": bool(ad.get("invisible", False)), "verifiable": bool(ad.get("verifiable", False)),
         "preset": bool(ad.get("preset", False))}
        for ad in attdefs
    ]
    actual_attdefs = [e.get("geometry") or {} for e in def_entities
                      if isinstance(e, dict) and (e.get("geometry") or {}).get("tag")]
    attdef_diff = _tagged_record_diff(expected_attdefs, actual_attdefs, ATTDEF_RECORD_FIELDS)

    insert_entity = None
    for e in (post_ir.get("entities") or []):
        if not isinstance(e, dict) or e.get("dxf_name") != "INSERT":
            continue
        g = e.get("geometry") or {}
        if g.get("block_name") == block_name:
            insert_entity = e
            break
    actual_attributes = ((insert_entity or {}).get("geometry") or {}).get("attributes") or []
    attribute_diff = _tagged_record_diff(attributes, actual_attributes, ATTRIBUTE_RECORD_FIELDS)

    result: Dict[str, Any] = {
        "schema": SCHEMA_ID, "op_name": "insert_attributes",
        "block_name": block_name, "expected_attdefs": expected_attdefs,
        "actual_attdefs": actual_attdefs, "attdef_diff": attdef_diff,
        "expected_attributes": attributes, "actual_attributes": actual_attributes,
        "attribute_diff": attribute_diff,
        "original_unchanged": orig, "run_dir": out_dir,
        "staged_output": envelope.get("staged_output"),
    }
    if block_def is None:
        result.update(status=gate.STATUS_HOLLOW, exit_code=gate.EXIT_HOLLOW,
                      reason="block %r not found in block_definitions[] after the write" % block_name)
    elif insert_entity is None:
        result.update(status=gate.STATUS_HOLLOW, exit_code=gate.EXIT_HOLLOW,
                      reason="no INSERT entity referencing block %r found after the write" % block_name)
    elif attdef_diff or attribute_diff:
        result.update(status=gate.STATUS_FAIL, exit_code=gate.EXIT_FAIL,
                      reason="record-diff is non-zero: attdef_diff=%s attribute_diff=%s"
                             % (attdef_diff, attribute_diff))
    else:
        result.update(status=gate.STATUS_OK, exit_code=gate.EXIT_OK)
    return result


def main(argv=None) -> int:
    import argparse
    ap = argparse.ArgumentParser(
        description="op_roundtrip_probe: op_id -> P-gate driver (F3). With no "
                    "arguments, runs an injected-apply_staged self-demo (no live runtime).")
    ap.add_argument("--op", dest="op_name", help="patch op_name, e.g. create_line")
    ap.add_argument("--dwg", dest="dwg_path", help="staging-source DWG path (LIVE leg)")
    ap.add_argument("--out-dir", dest="out_dir", help="run output directory (LIVE leg)")
    ap.add_argument("--start", nargs=3, type=float, metavar=("X", "Y", "Z"))
    ap.add_argument("--end", nargs=3, type=float, metavar=("X", "Y", "Z"))
    ap.add_argument("--center", nargs=3, type=float, metavar=("X", "Y", "Z"))
    ap.add_argument("--radius", type=float)
    ap.add_argument("--layer", default="0")
    args = ap.parse_args(argv)

    if not args.op_name or not args.dwg_path or not args.out_dir:
        return _selftest()

    def _point_arg(xyz):
        return {"x": xyz[0], "y": xyz[1], "z": xyz[2]}

    op_args: Dict[str, Any] = {"layer": args.layer}
    if args.start is not None:
        op_args["start"] = _point_arg(args.start)
    if args.end is not None:
        op_args["end"] = _point_arg(args.end)
    if args.center is not None:
        op_args["center"] = _point_arg(args.center)
    if args.radius is not None:
        op_args["radius"] = args.radius

    result = probe_roundtrip(args.op_name, op_args, args.dwg_path, args.out_dir)
    print(json.dumps(result, ensure_ascii=False, indent=2, default=str))
    return int(result.get("exit_code", 2))


if __name__ == "__main__":
    sys.exit(main())
