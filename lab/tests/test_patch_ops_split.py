#!/usr/bin/env python3
from __future__ import annotations

import unittest


_ORIGINAL_NATIVE_WRITE_OP_MAP = {
    "create_line": "write.entity.line",
    "create_circle": "write.entity.circle",
    "set_layer": "modify.entity.common",
    "create_layer": "write.layer.create",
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
    "create_dimstyle": "write.dimstyle.create",
    "create_mlinestyle": "write.mlinestyle.create",
    "copy_from_drawing": "transform.database.copy_from",
    "create_ucs": "write.ucs.create",
    "create_view": "write.view.create",
    "create_vport": "write.vport.create",
    "create_linetype": "write.linetype.create",
    "create_textstyle": "write.textstyle.create",
    "create_face3d": "write.entity.face",
    "create_solid2d": "write.entity.solid2d",
    "create_trace": "write.entity.trace",
    "set_entity_xdata_by_handle": "modify.entity.xdata",
    "create_point": "write.entity.point",
    "create_ray": "write.entity.ray",
    "create_xline": "write.entity.xline",
    "create_block": "write.block.simple_create",
    "append_block_entity": "write.block.append_entity",
    "create_attribdef": "write.entity.attribdef",
    "create_block_simple": "write.block.simple_create",
    "relink_hatch_assoc": "write.block.relink_hatch_assoc",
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


def _pt(arr):
    if not arr:
        return None
    return {"x": arr[0], "y": arr[1], "z": arr[2] if len(arr) > 2 else 0.0}


def _original_op_for(ent):
    g = ent.get("geometry") or {}
    kind = g.get("kind")
    layer = ent.get("layer")
    if kind == "line":
        return {"operation": "create_line",
                "args": {"start": _pt(g.get("start")), "end": _pt(g.get("end")), "layer": layer}}
    if kind == "circle":
        return {"operation": "create_circle",
                "args": {"center": _pt(g.get("center")), "radius": g.get("radius"), "layer": layer}}
    if kind == "block_reference":
        return {"operation": "insert_block",
                "args": {"name": g.get("block_name"), "position": _pt(g.get("position"))}}
    if kind == "text":
        return {"operation": "create_text",
                "args": {"position": _pt(g.get("position")), "text": g.get("text"),
                         "height": g.get("height", 2.5), "layer": layer}}
    if kind in ("lwpolyline", "polyline"):
        points = []
        for v in (g.get("vertices") or []):
            p = v.get("point") if isinstance(v, dict) else v
            if not p:
                continue
            points.append({"x": p[0], "y": p[1],
                           "bulge": (v.get("bulge", 0.0) if isinstance(v, dict) else 0.0)})
        return {"operation": "create_polyline",
                "args": {"points": points, "closed": int(bool(g.get("closed"))), "layer": layer}}
    if kind == "dimension":
        need = ("xline1_point", "xline2_point", "dim_line_point")
        if all(g.get(x) for x in need):
            return {"operation": "create_dimension",
                    "args": {"layer": layer, "dim_text": g.get("dim_text", ""),
                             "rotation": g.get("rotation", 0.0),
                             "xline1": _pt(g["xline1_point"]), "xline2": _pt(g["xline2_point"]),
                             "dim_line": _pt(g["dim_line_point"])}}
        return None
    return None


class TestNativeWriteOpMapAggregate(unittest.TestCase):
    def setUp(self):
        import patch_ops
        self.ops = patch_ops

    def test_aggregate_equals_pre_split_map(self):
        self.assertEqual(self.ops.NATIVE_WRITE_OP_MAP, _ORIGINAL_NATIVE_WRITE_OP_MAP)

    def test_family_write_op_maps_are_disjoint(self):
        from patch_ops import blocks, copies, db, entities, tables
        families = {"entities": entities.WRITE_OP_MAP, "blocks": blocks.WRITE_OP_MAP,
                    "tables": tables.WRITE_OP_MAP, "db": db.WRITE_OP_MAP, "copies": copies.WRITE_OP_MAP}
        seen = {}
        for fam_name, m in families.items():
            for op_id in m:
                self.assertNotIn(op_id, seen,
                                 "%s claimed by both %s and %s" % (op_id, seen.get(op_id), fam_name))
                seen[op_id] = fam_name
        self.assertEqual(set(seen), set(self.ops.NATIVE_WRITE_OP_MAP))


class TestIrOpForByteIdentical(unittest.TestCase):
    def setUp(self):
        import ir_to_patch
        self.mod = ir_to_patch

    def test_every_original_kind_branch_byte_identical(self):
        fixture = [
            {"handle": "1", "layer": "0",
             "geometry": {"kind": "line", "start": [0, 0, 0], "end": [1, 1, 0]}},
            {"handle": "2", "layer": "DIM",
             "geometry": {"kind": "circle", "center": [0, 0, 0], "radius": 2.5}},
            {"handle": "4", "layer": "TXT",
             "geometry": {"kind": "text", "position": [1, 1, 0], "text": "hi", "height": 3.0}},
            {"handle": "5", "layer": "0",
             "geometry": {"kind": "lwpolyline", "closed": True,
                          "vertices": [{"point": [0, 0], "bulge": 0.5}, [1, 1]]}},
            {"handle": "6", "layer": "DIM",
             "geometry": {"kind": "dimension", "dim_text": "100",
                          "xline1_point": [0, 0, 0], "xline2_point": [10, 0, 0],
                          "dim_line_point": [5, 1, 0]}},
            {"handle": "7", "layer": "DIM", "geometry": {"kind": "dimension"}},
            {"handle": "8", "layer": "0", "geometry": {"kind": "hatch"}},
        ]
        for ent in fixture:
            with self.subTest(handle=ent["handle"], kind=ent["geometry"]["kind"]):
                self.assertEqual(self.mod._op_for(ent), _original_op_for(ent))

    def test_build_patch_from_ir_end_to_end_counts(self):
        fixture = [
            {"handle": "1", "layer": "0", "geometry": {"kind": "line", "start": [0, 0, 0], "end": [1, 1, 0]}},
            {"handle": "7", "layer": "DIM", "geometry": {"kind": "dimension"}},
            {"handle": "8", "layer": "0", "geometry": {"kind": "hatch"}},
        ]
        patch, deferred = self.mod.build_patch_from_ir(
            {"entities": fixture}, {"staged_path": "s", "original_path": "o"}, "t")
        self.assertEqual(len(patch["operations"]), 1)
        self.assertEqual(len(deferred), 2)


if __name__ == "__main__":
    unittest.main()
