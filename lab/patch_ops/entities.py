#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""patch_ops.entities -- entity write ops (CAD OS Layer, Lane E family split).

Owns the entity family's slice of patch_engine.NATIVE_WRITE_OP_MAP /
_native_job_doc and ir_to_patch's entity IR-op-cases (line/circle/arc/text/
polyline/dimension/...). create_line, create_circle, set_layer, and (WAVE-1
TIER-1 T1, via tools/promote_op.py F2 promotion) create_arc/create_ellipse/
create_mpolygon/create_mtext/create_text/create_polyline/create_dimension/
set_entity_xdata have a live native handler today; the rest degrade to
not_implemented / deferred (no-fake-success) until a family ticket wires them.
P10 adds set_entity_xdata_by_handle (modify.entity.xdata) -- a genuinely NEW,
entity-HANDLE-targeted xdata write, distinct from set_entity_xdata above
(write.entity.set_xdata aliases to the DATABASE-level write.xdata.set, no
'handle' arg at all). See families/m08g_handlers.inc's "modify.entity.xdata"
branch for the ground truth.

CADOS F8 / H-5: set_layer is wired here (not patch_ops.tables) because its
real native handler is modify.entity.common -- an ENTITY mutation
(AcDbEntity::setLayer on a resolved 'handle'), not a symbol-table op. The
former mapping (write.layer.create) only ensured a layer existed and silently
ignored 'handle', so it never actually reassigned anything -- an active
fake-success. See src/Ariadne.AcadNative/families/m08g_handlers.inc's
"modify.entity.common" branch and the live Lane-A probe
lab/probe_modify.py::run_probe_common (R1) for the ground truth this
mapping is repointed at.
"""
from __future__ import annotations

from typing import Any, Dict, List, Optional

# patch op id -> native ObjectARX write op (operations.json, status
# "implemented"). Only these have a live native handler today.
WRITE_OP_MAP: Dict[str, str] = {
    "create_line": "write.entity.line",
    "create_circle": "write.entity.circle",
    "set_layer": "modify.entity.common",
    "create_arc": "write.entity.arc",
    "create_ellipse": "write.entity.ellipse",
    "create_mpolygon": "write.entity.mpolygon",
    "create_mtext": "write.entity.mtext",
    "create_text": "write.entity.text",
    "create_polyline": "write.entity.polyline",
    "create_dimension": "write.entity.dim.rotated",
    "set_entity_xdata": "write.entity.set_xdata",
    "create_spline": "write.entity.spline",
    "create_dimension_aligned": "write.entity.dim.aligned",
    "create_dimension_radial": "write.entity.dim.radial",
    "create_dimension_diametric": "write.entity.dim.diametric",
    "create_dimension_ordinate": "write.entity.dim.ordinate",
    "create_leader": "write.entity.leader",
    "create_mline": "write.entity.mline",
    "create_dimension_arc": "write.entity.dim.arc",
    "create_dimension_angular2line": "write.entity.dim.angular2line",
    "create_dimension_angular3pt": "write.entity.dim.angular3pt",
    "create_mleader": "write.entity.mleader",
    "create_polyline2d": "write.entity.polyline2d",
    "create_polyline2d_deep": "write.entity.polyline2d.deep",
    "create_polyline3d": "write.entity.polyline3d",
    "create_polygonmesh": "write.entity.polygonmesh",
    "create_polyfacemesh": "write.entity.polyfacemesh",
    "create_dimension_radiallarge": "write.entity.dim.radiallarge",
    "create_blockref": "write.entity.blockref",
    "create_face3d": "write.entity.face",
    "create_solid2d": "write.entity.solid2d",
    "create_trace": "write.entity.trace",
    # P10: entity-HANDLE-targeted xdata write (modify.entity.xdata) -- a
    # distinct op/handler from the pre-existing set_entity_xdata above
    # (write.entity.set_xdata, which aliases to the DATABASE-level
    # write.xdata.set and takes no 'handle'). See m08g_handlers.inc's
    # "modify.entity.xdata" branch for the ground truth.
    "set_entity_xdata_by_handle": "modify.entity.xdata",
    "create_point": "write.entity.point",
    "create_ray": "write.entity.ray",
    "create_xline": "write.entity.xline",
    "create_attribdef": "write.entity.attribdef",
    # wS-solids: ASM/solids family (m08g_handlers.inc) -- live-verified headless
    # (accoreconsole) via WaveS0's probe + this wave's B6 non-degeneracy gate
    # (lab/asm_probe_driver.py). registry policy.status_policy reconciled
    # from the stale M04 catalogued_not_runnable to implemented in the same
    # wave (config/operations.json).
    "create_solid3d_primitive": "write.entity.solid3d.primitive",
    "create_solid3d_extrude": "write.entity.solid3d.extrude",
    "create_solid3d_revolve": "write.entity.solid3d.revolve",
    "create_solid3d_sweep": "write.entity.solid3d.sweep",
    "create_solid3d_loft": "write.entity.solid3d.loft",
    "create_region": "write.entity.region",
    "create_surface": "write.entity.surface",
    "create_nurbsurface": "write.entity.nurbsurface",
    "create_body": "write.entity.body",
}


def _pt(arr: Any) -> Optional[Dict[str, float]]:
    """IR coordinate array [x,y,z] -> native job object {x,y,z}."""
    if not arr:
        return None
    return {"x": arr[0], "y": arr[1], "z": arr[2] if len(arr) > 2 else 0.0}


def ir_op_for(ent: Dict[str, Any]) -> Optional[Dict[str, Any]]:
    """Map one IR entity to a cad_patch operation, or None if not an entity
    kind this family regenerates."""
    g = ent.get("geometry") or {}
    kind = g.get("kind")
    layer = ent.get("layer")

    if kind == "line":
        return {"operation": "create_line",
                "args": {"start": _pt(g.get("start")), "end": _pt(g.get("end")), "layer": layer}}
    if kind == "circle":
        return {"operation": "create_circle",
                "args": {"center": _pt(g.get("center")), "radius": g.get("radius"), "layer": layer}}
    if kind == "arc":
        return {"operation": "create_arc",
                "args": {"center": _pt(g.get("center")), "radius": g.get("radius"),
                         "start_angle": g.get("start_angle"), "end_angle": g.get("end_angle"),
                         "layer": layer}}
    if kind == "ellipse":
        return {"operation": "create_ellipse",
                "args": {"center": _pt(g.get("center")), "normal": _pt(g.get("normal")),
                         "major_axis": _pt(g.get("major_axis")), "radius_ratio": g.get("radius_ratio"),
                         "start_angle": g.get("start_angle"), "end_angle": g.get("end_angle"),
                         "layer": layer}}
    if kind == "block_reference":
        # cb2-irmap/#129b: INSERT's real op is create_blockref (write.entity.
        # blockref, wired since w3-insert -- WRITE_OP_MAP/build_job_args
        # above already handle it) but this IR-kind case was never added, so
        # every INSERT fell through to patch_ops.blocks' now-removed
        # "insert_block" stand-in, an op id no registry entry declares
        # (regen/journal.json's "insert_block is not declared" warning).
        # block_name -> "name" is build_job_args' job, not this one's -- see
        # its write.entity.blockref branch above.
        return {"operation": "create_blockref",
                "args": {"block_name": g.get("block_name"), "position": _pt(g.get("position")),
                         "scale": _pt(g.get("scale")), "rotation": g.get("rotation"), "layer": layer}}
    # --- Tier 2 (WAVE-1 TIER-1 T1 promoted create_text/create_polyline to a
    # live native handler; the gate below is now just "is this IR kind ever
    # produced", not "is the op runnable") ---
    if kind == "text":
        return {"operation": "create_text",
                "args": {"position": _pt(g.get("position")), "text": g.get("text"),
                         "height": g.get("height", 2.5), "layer": layer}}
    if kind == "mtext":
        return {"operation": "create_mtext",
                "args": {"position": _pt(g.get("position")), "text": g.get("text"),
                         "height": g.get("height", 2.5), "layer": layer}}
    if kind == "lwpolyline":
        points: List[Dict[str, float]] = []
        for v in (g.get("vertices") or []):
            p = v.get("point") if isinstance(v, dict) else v
            if not p:
                continue
            points.append({"x": p[0], "y": p[1],
                           "bulge": (v.get("bulge", 0.0) if isinstance(v, dict) else 0.0)})
        return {"operation": "create_polyline",
                "args": {"points": points, "closed": int(bool(g.get("closed"))), "layer": layer}}
    if kind == "polyline":
        # #119: AcDb2dPolyline (true legacy 2D) and AcDb3dPolyline both
        # normalize to IR kind "polyline"/dxf_name POLYLINE (ir_builder.py's
        # _NATIVE_CLASS_TO_DXF_KIND) -- lifting either one through the
        # "lwpolyline" branch above regenerates a real LWPOLYLINE instead,
        # a silent legacy-type downgrade (capstone evidence: POLYLINE
        # attempted=2 removed=2 + LWPOLYLINE added=2). The two are
        # distinguished only by the entity's own "class"; each gets its own
        # real write op instead of being folded into create_polyline.
        native_class = ent.get("class")
        if native_class == "AcDb2dPolyline":
            deep_points: List[Dict[str, float]] = []
            for v in (g.get("vertices") or []):
                if not isinstance(v, dict):
                    continue
                p = v.get("point")
                if not p:
                    continue
                deep_points.append({"x": p[0], "y": p[1], "bulge": v.get("bulge", 0.0),
                                    "start_width": v.get("start_width", 0.0),
                                    "end_width": v.get("end_width", 0.0)})
            return {"operation": "create_polyline2d_deep",
                    "args": {"points": deep_points, "closed": int(bool(g.get("closed"))),
                             "elevation": g.get("elevation", 0.0),
                             "default_start_width": g.get("default_start_width", 0.0),
                             "default_end_width": g.get("default_end_width", 0.0),
                             "layer": layer}}
        if native_class == "AcDb3dPolyline":
            poly3d_points = []
            for v in (g.get("vertices") or []):
                p = v.get("point") if isinstance(v, dict) else v
                pt = _pt(p)
                if pt is not None:
                    poly3d_points.append(pt)
            return {"operation": "create_polyline3d",
                    "args": {"points": poly3d_points, "layer": layer}}
        return None  # unrecognized class for a "polyline"-kind entity -> honest deferral
    # --- Tier 3 (requires dimension extraction to populate geometry) ---
    if kind == "dimension":
        need = ("xline1_point", "xline2_point", "dim_line_point")
        if all(g.get(x) for x in need):
            return {"operation": "create_dimension",
                    "args": {"layer": layer, "dim_text": g.get("dim_text", ""),
                             "rotation": g.get("rotation", 0.0),
                             "xline1": _pt(g["xline1_point"]), "xline2": _pt(g["xline2_point"]),
                             "dim_line": _pt(g["dim_line_point"])}}
        return None  # extraction not landed yet -> deferred
    if kind == "point":
        return {"operation": "create_point",
                "args": {"position": _pt(g.get("position")), "layer": layer}}
    if kind == "ray":
        return {"operation": "create_ray",
                "args": {"base": _pt(g.get("base_point")), "direction": _pt(g.get("unit_dir")),
                         "layer": layer}}
    if kind == "xline":
        return {"operation": "create_xline",
                "args": {"base": _pt(g.get("base_point")), "direction": _pt(g.get("unit_dir")),
                         "layer": layer}}
    return None
