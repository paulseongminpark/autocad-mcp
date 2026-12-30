#!/usr/bin/env python3
from __future__ import annotations

import math
import os
import unittest


import cad_op_gate
import op_roundtrip_probe as probe
import patch_conditions

IR_SCHEMA_ID = probe.IR_SCHEMA_ID


class TestResolveNativeOp(unittest.TestCase):
    def test_create_line_resolves_against_real_patch_ops(self):
        import patch_ops
        self.assertEqual(probe.resolve_native_op("create_line", patch_ops_mod=patch_ops),
                        "write.entity.line")

    def test_create_circle_resolves_against_real_patch_ops(self):
        import patch_ops
        self.assertEqual(probe.resolve_native_op("create_circle", patch_ops_mod=patch_ops),
                        "write.entity.circle")

    def test_unwired_op_resolves_to_none(self):
        import patch_ops
        self.assertIsNone(probe.resolve_native_op("create_hatch", patch_ops_mod=patch_ops))
        self.assertNotIn("create_hatch", patch_ops.NATIVE_WRITE_OP_MAP,
                         "fixture premise: create_hatch must genuinely be unwired today")

    def test_missing_patch_ops_sibling_resolves_to_none(self):
        self.assertIsNone(probe.resolve_native_op("create_line", patch_ops_mod=object()))


class TestExpectedIrForOp(unittest.TestCase):
    def test_create_line_builds_line_geometry(self):
        ir = probe.expected_ir_for_op("create_line", {"start": [0, 0, 0], "end": [10, 0, 0], "layer": "DIM"})
        self.assertEqual(ir["schema"], IR_SCHEMA_ID)
        ent = ir["entities"][0]
        self.assertEqual(ent["dxf_name"], "LINE")
        self.assertEqual(ent["layer"], "DIM")
        self.assertEqual(ent["geometry"], {"kind": "line", "start": [0, 0, 0], "end": [10, 0, 0]})

    def test_create_circle_builds_circle_geometry(self):
        ir = probe.expected_ir_for_op("create_circle", {"center": [1, 2, 0], "radius": 3.0, "layer": "0"})
        ent = ir["entities"][0]
        self.assertEqual(ent["dxf_name"], "CIRCLE")
        self.assertEqual(ent["geometry"], {"kind": "circle", "center": [1, 2, 0], "radius": 3.0})

    def test_default_layer_is_zero(self):
        ir = probe.expected_ir_for_op("create_line", {"start": [0, 0, 0], "end": [10, 0, 0]})
        self.assertEqual(ir["entities"][0]["layer"], "0")

    def test_create_arc_builds_arc_geometry(self):
        ir = probe.expected_ir_for_op(
            "create_arc", {"center": [1, 2, 0], "radius": 5.0,
                          "start_angle": 0.0, "end_angle": 1.5707963267948966, "layer": "DIM"})
        ent = ir["entities"][0]
        self.assertEqual(ent["dxf_name"], "ARC")
        self.assertEqual(ent["layer"], "DIM")
        self.assertEqual(ent["geometry"],
                         {"kind": "arc", "center": [1, 2, 0], "radius": 5.0,
                          "start_angle": 0.0, "end_angle": 1.5707963267948966})
        self.assertNotIn("normal", ent["geometry"])

    def test_create_text_builds_text_geometry_with_height(self):
        ir = probe.expected_ir_for_op(
            "create_text", {"position": [0, 0, 0], "text": "hello", "height": 2.5, "layer": "0"})
        ent = ir["entities"][0]
        self.assertEqual(ent["dxf_name"], "TEXT")
        self.assertEqual(ent["geometry"],
                         {"kind": "text", "position": [0, 0, 0], "text": "hello", "height": 2.5})

    def test_create_mtext_builds_mtext_geometry_with_height(self):
        ir = probe.expected_ir_for_op(
            "create_mtext", {"position": [1, 1, 0], "text": "note", "height": 3.0, "layer": "0"})
        ent = ir["entities"][0]
        self.assertEqual(ent["dxf_name"], "MTEXT")
        self.assertEqual(ent["geometry"],
                         {"kind": "mtext", "position": [1, 1, 0], "text": "note", "height": 3.0})

    def test_create_polyline_builds_vertices_with_bulge_and_closed(self):
        ir = probe.expected_ir_for_op(
            "create_polyline",
            {"points": [{"x": 0, "y": 0, "bulge": 0.5}, {"x": 10, "y": 0, "bulge": 0.0}],
             "closed": 1, "layer": "0"})
        ent = ir["entities"][0]
        self.assertEqual(ent["dxf_name"], "LWPOLYLINE")
        self.assertEqual(ent["geometry"],
                         {"kind": "lwpolyline",
                          "vertices": [{"point": [0, 0, 0.0], "bulge": 0.5},
                                      {"point": [10, 0, 0.0], "bulge": 0.0}],
                          "closed": True})

    def test_create_ellipse_builds_ellipse_geometry(self):
        ir = probe.expected_ir_for_op(
            "create_ellipse",
            {"center": [1, 2, 0], "normal": [0, 0, 1], "major_axis": [3, 0, 0],
             "radius_ratio": 0.5, "start_angle": 0.0, "end_angle": 6.283185307179586,
             "layer": "DIM"})
        ent = ir["entities"][0]
        self.assertEqual(ent["dxf_name"], "ELLIPSE")
        self.assertEqual(ent["layer"], "DIM")
        self.assertEqual(ent["geometry"],
                         {"kind": "ellipse", "center": [1, 2, 0], "normal": [0, 0, 1],
                          "major_axis": [3, 0, 0], "radius_ratio": 0.5,
                          "start_angle": 0.0, "end_angle": 6.283185307179586})

    def test_create_point_builds_point_geometry(self):
        ir = probe.expected_ir_for_op(
            "create_point", {"position": [5, 6, 0], "layer": "PNT"})
        ent = ir["entities"][0]
        self.assertEqual(ent["dxf_name"], "POINT")
        self.assertEqual(ent["layer"], "PNT")
        self.assertEqual(ent["geometry"], {"kind": "point", "position": [5, 6, 0]})

    def test_create_ray_builds_normalized_unit_dir(self):
        ir = probe.expected_ir_for_op(
            "create_ray", {"base": [1, 1, 0], "direction": [3, 4, 0], "layer": "0"})
        ent = ir["entities"][0]
        self.assertEqual(ent["dxf_name"], "RAY")
        self.assertEqual(ent["geometry"]["base_point"], [1, 1, 0])
        self.assertEqual(ent["geometry"]["unit_dir"], [0.6, 0.8, 0.0])

    def test_create_xline_builds_normalized_unit_dir(self):
        ir = probe.expected_ir_for_op(
            "create_xline", {"base": [2, 3, 0], "direction": [0, 5, 0], "layer": "0"})
        ent = ir["entities"][0]
        self.assertEqual(ent["dxf_name"], "XLINE")
        self.assertEqual(ent["geometry"]["base_point"], [2, 3, 0])
        self.assertEqual(ent["geometry"]["unit_dir"], [0.0, 1.0, 0.0])

    def test_create_dimension_builds_dimension_geometry(self):
        ir = probe.expected_ir_for_op(
            "create_dimension",
            {"xline1": [0, 0, 0], "xline2": [100, 0, 0], "dim_line": [50, 20, 0],
             "rotation": 0.0, "layer": "0"})
        ent = ir["entities"][0]
        self.assertEqual(ent["dxf_name"], "DIMENSION")
        self.assertEqual(ent["geometry"],
                         {"kind": "dimension", "xline1_point": [0, 0, 0],
                          "xline2_point": [100, 0, 0], "dim_line_point": [100.0, 20.0, 0],
                          "rotation": 0.0, "measurement": 100.0})
        self.assertNotIn("dim_block_handle", ent["geometry"])
        self.assertNotIn("dim_block_name", ent["geometry"])

    def test_create_dimension_aligned_builds_dimension_geometry(self):
        ir = probe.expected_ir_for_op(
            "create_dimension_aligned",
            {"xline1": [0, 0, 0], "xline2": [60, 80, 0], "dim_line": [20, 60, 0], "layer": "0"})
        ent = ir["entities"][0]
        self.assertEqual(ent["dxf_name"], "DIMENSION")
        geom = ent["geometry"]
        self.assertEqual(geom["kind"], "dimension")
        self.assertEqual(geom["xline1_point"], [0, 0, 0])
        self.assertEqual(geom["xline2_point"], [60, 80, 0])
        self.assertAlmostEqual(geom["dim_line_point"][0], 44.0)
        self.assertAlmostEqual(geom["dim_line_point"][1], 92.0)
        self.assertAlmostEqual(geom["dim_line_point"][2], 0.0)
        self.assertAlmostEqual(geom["measurement"], 100.0)
        self.assertNotIn("rotation", geom)
        self.assertNotIn("dim_block_handle", geom)
        self.assertNotIn("dim_block_name", geom)

    def test_create_dimension_radial_builds_dimension_geometry(self):
        ir = probe.expected_ir_for_op(
            "create_dimension_radial",
            {"center": [0, 0, 0], "chord_point": [10, 0, 0], "leader_length": 5.0, "layer": "0"})
        ent = ir["entities"][0]
        self.assertEqual(ent["dxf_name"], "DIMENSION")
        self.assertEqual(ent["geometry"], {
            "kind": "dimension", "center": [0, 0, 0], "chord_point": [10, 0, 0],
            "measurement": 10.0,
        })
        self.assertNotIn("leader_length", ent["geometry"])

    def test_create_dimension_diametric_builds_dimension_geometry(self):
        ir = probe.expected_ir_for_op(
            "create_dimension_diametric",
            {"chord_point": [-10, 0, 0], "far_chord_point": [10, 0, 0],
             "leader_length": 5.0, "layer": "0"})
        ent = ir["entities"][0]
        self.assertEqual(ent["dxf_name"], "DIMENSION")
        self.assertEqual(ent["geometry"], {
            "kind": "dimension", "chord_point": [-10, 0, 0], "far_chord_point": [10, 0, 0],
            "measurement": 20.0,
        })
        self.assertNotIn("leader_length", ent["geometry"])

    def test_create_dimension_radiallarge_builds_dimension_geometry(self):
        ir = probe.expected_ir_for_op(
            "create_dimension_radiallarge",
            {"center": [0, 0, 0], "chord_point": [50, 0, 0],
             "override_center": [0, -80, 0], "jog_point": [25, -40, 0],
             "jog_angle": 0.785398163397448, "layer": "0"})
        ent = ir["entities"][0]
        self.assertEqual(ent["dxf_name"], "DIMENSION")
        self.assertEqual(ent["geometry"], {
            "kind": "dimension", "center": [0, 0, 0], "chord_point": [50, 0, 0],
            "override_center": [0, -80, 0], "jog_point": [25, -40, 0],
            "jog_angle": 0.785398163397448, "measurement": 50.0,
        })

    def test_create_dimension_radiallarge_jog_angle_defaults_to_45deg(self):
        ir = probe.expected_ir_for_op(
            "create_dimension_radiallarge",
            {"center": [0, 0, 0], "chord_point": [50, 0, 0],
             "override_center": [0, -80, 0], "jog_point": [25, -40, 0], "layer": "0"})
        geom = ir["entities"][0]["geometry"]
        self.assertAlmostEqual(geom["jog_angle"], 0.785398163397448, places=12)

    def test_create_spline_builds_spline_geometry(self):
        ir = probe.expected_ir_for_op(
            "create_spline",
            {"points": [[0, 0, 0], [10, 5, 0], [20, 0, 0], [30, 8, 0]], "layer": "0"})
        ent = ir["entities"][0]
        self.assertEqual(ent["dxf_name"], "SPLINE")
        self.assertEqual(ent["geometry"], {
            "kind": "spline", "degree": 3, "closed": False,
            "fit_points": [[0, 0, 0], [10, 5, 0], [20, 0, 0], [30, 8, 0]],
        })
        self.assertNotIn("spline_control_points", ent["geometry"])
        self.assertNotIn("spline_knots", ent["geometry"])

    def test_create_spline_honors_explicit_order(self):
        ir = probe.expected_ir_for_op(
            "create_spline", {"points": [[0, 0, 0], [10, 0, 0]], "order": 2, "layer": "0"})
        self.assertEqual(ir["entities"][0]["geometry"]["degree"], 1)

    def test_create_dimension_ordinate_builds_dimension_geometry(self):
        ir = probe.expected_ir_for_op(
            "create_dimension_ordinate",
            {"defining_point": [10, 5, 0], "leader_end_point": [10, 15, 0], "layer": "0"})
        ent = ir["entities"][0]
        self.assertEqual(ent["dxf_name"], "DIMENSION")
        self.assertEqual(ent["geometry"], {
            "kind": "dimension", "defining_point": [10, 5, 0],
            "leader_end_point": [10, 15, 0], "use_x_axis": True, "measurement": 10,
        })
        self.assertNotIn("origin", ent["geometry"])

    def test_create_dimension_ordinate_honors_explicit_use_x_axis(self):
        ir = probe.expected_ir_for_op(
            "create_dimension_ordinate",
            {"defining_point": [10, 5, 0], "leader_end_point": [0, 15, 0],
             "use_x_axis": 0, "layer": "0"})
        geom = ir["entities"][0]["geometry"]
        self.assertEqual(geom["use_x_axis"], False)
        self.assertEqual(geom["measurement"], 5)

    def test_create_dimension_arc_builds_dimension_geometry(self):
        ir = probe.expected_ir_for_op(
            "create_dimension_arc",
            {"center": [0, 0, 0], "xline1": [50, 0, 0], "xline2": [0, 50, 0],
             "arc_point": [35.35533905932738, 35.35533905932738, 0], "layer": "0"})
        ent = ir["entities"][0]
        self.assertEqual(ent["dxf_name"], "DIMENSION")
        self.assertEqual(ent["geometry"], {
            "kind": "dimension", "center": [0, 0, 0],
            "xline1_point": [50, 0, 0], "xline2_point": [0, 50, 0],
            "arc_point": [50 * math.cos(math.pi / 6), 50 * math.sin(math.pi / 6), 0.0],
            "measurement": 50 * math.pi / 2,
        })

    def test_create_dimension_angular2line_builds_dimension_geometry(self):
        ir = probe.expected_ir_for_op(
            "create_dimension_angular2line",
            {"xline1_start": [10, 0, 0], "xline1_end": [30, 0, 0],
             "xline2_start": [0, 10, 0], "xline2_end": [0, 30, 0],
             "arc_point": [40 * math.cos(math.pi / 3), 40 * math.sin(math.pi / 3), 0], "layer": "0"})
        ent = ir["entities"][0]
        self.assertEqual(ent["dxf_name"], "DIMENSION")
        self.assertEqual(ent["geometry"], {
            "kind": "dimension",
            "xline1_start": [10, 0, 0], "xline1_end": [30, 0, 0],
            "xline2_start": [0, 10, 0], "xline2_end": [0, 30, 0],
            "arc_point": [40 * math.cos(math.pi / 6), 40 * math.sin(math.pi / 6), 0.0],
            "measurement": math.pi / 2,
        })

    def test_create_dimension_angular3pt_builds_dimension_geometry(self):
        ir = probe.expected_ir_for_op(
            "create_dimension_angular3pt",
            {"center": [0, 0, 0], "xline1": [50, 0, 0], "xline2": [0, 50, 0],
             "arc_point": [35.35533905932738, 35.35533905932738, 0], "layer": "0"})
        ent = ir["entities"][0]
        self.assertEqual(ent["dxf_name"], "DIMENSION")
        self.assertEqual(ent["geometry"], {
            "kind": "dimension", "center": [0, 0, 0],
            "xline1_point": [50, 0, 0], "xline2_point": [0, 50, 0],
            "arc_point": [50 * math.cos(math.pi / 6), 50 * math.sin(math.pi / 6), 0.0],
            "measurement": math.pi / 2,
        })

    def test_create_dimension_angular3pt_arc_point_radius_is_input_not_xline1(self):
        cx, cy, r, arc_r = 10.0, -5.0, 30.0, 18.0
        a1, a2, ain = math.radians(20), math.radians(140), math.radians(80)
        xline1 = [cx + r * math.cos(a1), cy + r * math.sin(a1), 0.0]
        xline2 = [cx + r * math.cos(a2), cy + r * math.sin(a2), 0.0]
        arc_point_arg = [cx + arc_r * math.cos(ain), cy + arc_r * math.sin(ain), 0.0]
        ir = probe.expected_ir_for_op(
            "create_dimension_angular3pt",
            {"center": [cx, cy, 0.0], "xline1": xline1, "xline2": xline2,
             "arc_point": arc_point_arg, "layer": "0"})
        geom = ir["entities"][0]["geometry"]
        third_angle = math.radians(20 + 120 / 3.0)
        self.assertEqual(geom["arc_point"],
                          [cx + arc_r * math.cos(third_angle), cy + arc_r * math.sin(third_angle), 0.0])
        self.assertAlmostEqual(geom["measurement"], math.radians(120), places=12)

    def test_create_leader_builds_leader_geometry(self):
        ir = probe.expected_ir_for_op(
            "create_leader",
            {"vertices": [[0, 0, 0], [10, 10, 0], [20, 10, 0]], "layer": "0"})
        ent = ir["entities"][0]
        self.assertEqual(ent["dxf_name"], "LEADER")
        self.assertEqual(ent["geometry"], {
            "kind": "leader",
            "vertices": [{"point": [0, 0, 0]}, {"point": [10, 10, 0]}, {"point": [20, 10, 0]}],
            "has_arrow_head": True, "splined": False,
        })

    def test_create_leader_falls_back_to_points_key(self):
        ir = probe.expected_ir_for_op(
            "create_leader", {"points": [[1, 1, 0], [5, 5, 0]], "layer": "0"})
        self.assertEqual(ir["entities"][0]["geometry"]["vertices"],
                         [{"point": [1, 1, 0]}, {"point": [5, 5, 0]}])

    def test_create_mleader_builds_leader_geometry(self):
        ir = probe.expected_ir_for_op(
            "create_mleader",
            {"vertices": [[0, 0, 0], [15, 10, 0], [30, 0, 0]],
             "text": "Multi Vertex", "height": 3.0, "layer": "0"})
        ent = ir["entities"][0]
        self.assertEqual(ent["dxf_name"], "MULTILEADER")
        self.assertEqual(ent["geometry"], {
            "kind": "leader",
            "vertices": [{"point": [0, 0, 0]}, {"point": [15, 10, 0]}, {"point": [30, 0, 0]}],
            "text": "Multi Vertex", "height": 3.0,
        })

    def test_create_mleader_falls_back_to_points_key(self):
        ir = probe.expected_ir_for_op(
            "create_mleader",
            {"points": [[1, 1, 0], [5, 5, 0]], "text": "Via points", "height": 2.5, "layer": "0"})
        self.assertEqual(ir["entities"][0]["geometry"]["vertices"],
                         [{"point": [1, 1, 0]}, {"point": [5, 5, 0]}])

    def test_create_blockref_builds_block_reference_geometry(self):
        ir = probe.expected_ir_for_op(
            "create_blockref",
            {"block_name": "AGENT_TEST_BLOCK",
             "position": {"x": 10.0, "y": 20.0, "z": 0.0},
             "scale": {"x": 2.0, "y": 3.0, "z": 1.0},
             "rotation": 0.5, "layer": "0"})
        ent = ir["entities"][0]
        self.assertEqual(ent["dxf_name"], "INSERT")
        self.assertEqual(ent["geometry"], {
            "kind": "block_reference",
            "position": [10.0, 20.0, 0.0],
            "scale": [2.0, 3.0, 1.0],
            "rotation": 0.5,
            "block_name": "AGENT_TEST_BLOCK",
        })

    def test_create_blockref_scale_and_rotation_default_when_omitted(self):
        ir = probe.expected_ir_for_op(
            "create_blockref",
            {"block_name": "AGENT_TEST_BLOCK",
             "position": {"x": 0.0, "y": 0.0, "z": 0.0}, "layer": "0"})
        geom = ir["entities"][0]["geometry"]
        self.assertEqual(geom["scale"], [1.0, 1.0, 1.0])
        self.assertEqual(geom["rotation"], 0.0)

    def test_create_attribdef_builds_attribute_geometry(self):
        ir = probe.expected_ir_for_op(
            "create_attribdef",
            {"position": {"x": 1.0, "y": 2.0, "z": 0.0}, "text": "DEFAULT",
             "tag": "PART_NO", "prompt": "Enter part number", "height": 2.5,
             "invisible": True, "layer": "0"})
        ent = ir["entities"][0]
        self.assertEqual(ent["dxf_name"], "ATTDEF")
        self.assertEqual(ent["geometry"], {
            "kind": "attribute",
            "position": [1.0, 2.0, 0.0],
            "text": "DEFAULT",
            "height": 2.5,
            "tag": "PART_NO",
            "prompt": "Enter part number",
            "constant": False,
            "invisible": True,
            "verifiable": False,
            "preset": False,
        })

    def test_create_attribdef_defaults_when_omitted(self):
        ir = probe.expected_ir_for_op("create_attribdef", {"tag": "T1"})
        geom = ir["entities"][0]["geometry"]
        self.assertEqual(geom["position"], [0.0, 0.0, 0.0])
        self.assertEqual(geom["height"], 1.0)
        self.assertEqual(geom["text"], "")
        self.assertEqual(geom["prompt"], "")
        for flag in ("constant", "invisible", "verifiable", "preset"):
            self.assertIs(geom[flag], False)

    def test_create_polyline2d_builds_lwpolyline_geometry(self):
        ir = probe.expected_ir_for_op(
            "create_polyline2d",
            {"points": [{"x": 0, "y": 0, "bulge": 0}, {"x": 10, "y": 0, "bulge": 0.5},
                        {"x": 10, "y": 10, "bulge": 0}],
             "closed": 1, "layer": "0"})
        ent = ir["entities"][0]
        self.assertEqual(ent["dxf_name"], "LWPOLYLINE")
        self.assertEqual(ent["geometry"], {
            "kind": "lwpolyline",
            "vertices": [{"point": [0, 0, 0.0], "bulge": 0},
                        {"point": [10, 0, 0.0], "bulge": 0.5},
                        {"point": [10, 10, 0.0], "bulge": 0}],
            "closed": True,
        })

    def test_create_polyline3d_builds_polyline_geometry(self):
        ir = probe.expected_ir_for_op(
            "create_polyline3d",
            {"points": [{"x": 0, "y": 0, "z": 0}, {"x": 10, "y": 0, "z": 5},
                        {"x": 10, "y": 10, "z": 8}],
             "closed": 1, "layer": "0"})
        ent = ir["entities"][0]
        self.assertEqual(ent["dxf_name"], "POLYLINE")
        self.assertEqual(ent["geometry"], {
            "kind": "polyline",
            "vertices": [{"point": [0, 0, 0]}, {"point": [10, 0, 5]}, {"point": [10, 10, 8]}],
            "closed": False,
        })

    def test_create_polygonmesh_builds_polygon_mesh_geometry(self):
        ir = probe.expected_ir_for_op(
            "create_polygonmesh",
            {"m_size": 2, "n_size": 3,
             "points": [{"x": 0, "y": 0, "z": 0}, {"x": 1, "y": 0, "z": 0}, {"x": 2, "y": 0, "z": 0},
                        {"x": 0, "y": 1, "z": 5}, {"x": 1, "y": 1, "z": 5}, {"x": 2, "y": 1, "z": 5}],
             "layer": "0"})
        ent = ir["entities"][0]
        self.assertEqual(ent["dxf_name"], "POLYLINE")
        self.assertEqual(ent["geometry"], {
            "kind": "polygon_mesh",
            "m_size": 2, "n_size": 3,
            "m_closed": False, "n_closed": False,
            "vertices": [{"point": [0, 0, 0]}, {"point": [1, 0, 0]}, {"point": [2, 0, 0]},
                        {"point": [0, 1, 5]}, {"point": [1, 1, 5]}, {"point": [2, 1, 5]}],
        })

    def test_create_polyfacemesh_builds_poly_face_mesh_geometry(self):
        ir = probe.expected_ir_for_op(
            "create_polyfacemesh",
            {"points": [{"x": 0, "y": 0, "z": 0}, {"x": 10, "y": 0, "z": 0},
                        {"x": 10, "y": 10, "z": 0}, {"x": 0, "y": 10, "z": 0}],
             "layer": "0"})
        ent = ir["entities"][0]
        self.assertEqual(ent["dxf_name"], "POLYLINE")
        self.assertEqual(ent["geometry"], {
            "kind": "poly_face_mesh",
            "vertices": [{"point": [0, 0, 0]}, {"point": [10, 0, 0]},
                        {"point": [10, 10, 0]}, {"point": [0, 10, 0]}],
            "faces": [[1, 2, 3, 4]],
        })

    def test_create_mline_builds_mline_geometry(self):
        ir = probe.expected_ir_for_op(
            "create_mline",
            {"points": [[0, 0, 0], [10, 0, 0], [10, 10, 0]], "layer": "0"})
        ent = ir["entities"][0]
        self.assertEqual(ent["dxf_name"], "MLINE")
        self.assertEqual(ent["geometry"], {
            "kind": "mline",
            "vertices": [{"point": [0, 0, 0]}, {"point": [10, 0, 0]}, {"point": [10, 10, 0]}],
            "closed": False,
            "style": "Standard", "style_scale": 1.0, "justification": 0, "normal": [0.0, 0.0, 1.0],
            "start_caps": True, "end_caps": True,
        })

    def test_create_mline_falls_back_to_vertices_key(self):
        ir = probe.expected_ir_for_op(
            "create_mline", {"vertices": [[1, 1, 0], [5, 5, 0]], "layer": "0"})
        self.assertEqual(ir["entities"][0]["geometry"]["vertices"],
                         [{"point": [1, 1, 0]}, {"point": [5, 5, 0]}])

    def test_create_mline_honors_explicit_closed(self):
        ir = probe.expected_ir_for_op(
            "create_mline",
            {"points": [[0, 0, 0], [10, 0, 0], [10, 10, 0]], "closed": 1, "layer": "0"})
        self.assertEqual(ir["entities"][0]["geometry"]["closed"], True)

    def test_unbuildable_op_raises_not_implemented_error(self):
        with self.assertRaises(NotImplementedError):
            probe.expected_ir_for_op("create_mpolygon", {})

    def test_mpolygon_xdata_remain_unbuildable(self):
        for op_name in ("create_mpolygon", "set_entity_xdata"):
            with self.assertRaises(NotImplementedError):
                probe.expected_ir_for_op(op_name, {})


class TestAddedEntitiesIr(unittest.TestCase):
    def test_resolves_full_entity_not_just_summary_fields(self):
        pre_ir = {"schema": IR_SCHEMA_ID, "entities": []}
        new_entity = {"handle": "9F1", "dxf_name": "LINE", "layer": "DIM",
                     "geometry": {"kind": "line", "start": [0.0, 0.0, 0.0], "end": [10.0, 0.0, 0.0]}}
        post_ir = {"schema": IR_SCHEMA_ID, "entities": [new_entity]}
        actual = probe.added_entities_ir(pre_ir, post_ir)
        self.assertEqual(actual["entities"], [new_entity])

    def test_unchanged_entities_are_excluded(self):
        shared = {"handle": "1A", "dxf_name": "LINE", "layer": "0",
                 "geometry": {"kind": "line", "start": [0.0, 0.0, 0.0], "end": [1.0, 0.0, 0.0]}}
        new_entity = {"handle": "1B", "dxf_name": "CIRCLE", "layer": "0",
                     "geometry": {"kind": "circle", "center": [0.0, 0.0, 0.0], "radius": 1.0}}
        pre_ir = {"schema": IR_SCHEMA_ID, "entities": [dict(shared)]}
        post_ir = {"schema": IR_SCHEMA_ID, "entities": [dict(shared), new_entity]}
        actual = probe.added_entities_ir(pre_ir, post_ir)
        self.assertEqual([e["handle"] for e in actual["entities"]], ["1B"])


def _fake_apply_staged(post_entity, *, status="ok", reason=None, original_unchanged=True,
                      pre_entities=None):
    def _fn(patch, dwg_path, out_dir):
        pre_ir = {"schema": IR_SCHEMA_ID, "entities": list(pre_entities or [])}
        post_ir = {"schema": IR_SCHEMA_ID, "entities": list(pre_entities or []) + [dict(post_entity)]}
        envelope = {"status": status}
        if reason is not None:
            envelope["reason"] = reason
        if status == "ok":
            envelope["original_unchanged"] = {"unchanged": original_unchanged}
            envelope["pre_ir"] = pre_ir
            envelope["post_ir"] = post_ir
        return envelope
    return _fn


class TestProbeRoundtrip(unittest.TestCase):
    def test_not_wired_op_is_exit_3_before_any_apply_staged_call(self):
        def _must_not_be_called(patch, dwg_path, out_dir):
            raise AssertionError("apply_staged must never be called for an unwired op_name")
        result = probe.probe_roundtrip("create_hatch", {}, "fake.dwg", "fake_out",
                                       apply_staged=_must_not_be_called)
        self.assertEqual(result["status"], cad_op_gate.STATUS_NOT_IMPLEMENTED)
        self.assertEqual(result["exit_code"], cad_op_gate.EXIT_NOT_IMPLEMENTED)

    def test_matching_roundtrip_is_exit_0(self):
        entity = {"handle": "9F1", "dxf_name": "LINE", "layer": "DIM",
                  "geometry": {"kind": "line", "start": [0.0, 0.0, 0.0], "end": [100.0, 0.0, 0.0]}}
        result = probe.probe_roundtrip(
            "create_line", {"start": [0, 0, 0], "end": [100, 0, 0], "layer": "DIM"},
            "fake.dwg", "fake_out", apply_staged=_fake_apply_staged(entity))
        self.assertEqual(result["status"], cad_op_gate.STATUS_OK)
        self.assertEqual(result["exit_code"], cad_op_gate.EXIT_OK)
        self.assertEqual(result["native_op"], "write.entity.line")

    def test_matching_arc_roundtrip_is_exit_0(self):
        entity = {"handle": "9F2", "dxf_name": "ARC", "layer": "0",
                  "geometry": {"kind": "arc", "center": [5.0, 5.0, 0.0], "radius": 2.5,
                              "start_angle": 0.0, "end_angle": 3.14159265358979}}
        result = probe.probe_roundtrip(
            "create_arc",
            {"center": [5, 5, 0], "radius": 2.5, "start_angle": 0.0,
             "end_angle": 3.14159265358979, "layer": "0"},
            "fake.dwg", "fake_out", apply_staged=_fake_apply_staged(entity))
        self.assertEqual(result["status"], cad_op_gate.STATUS_OK)
        self.assertEqual(result["exit_code"], cad_op_gate.EXIT_OK)
        self.assertEqual(result["native_op"], "write.entity.arc")

    def test_shifted_roundtrip_is_exit_1(self):
        entity = {"handle": "9F1", "dxf_name": "LINE", "layer": "DIM",
                  "geometry": {"kind": "line", "start": [0.0, 0.0, 0.0], "end": [100.0, 5.0, 0.0]}}
        result = probe.probe_roundtrip(
            "create_line", {"start": [0, 0, 0], "end": [100, 0, 0], "layer": "DIM"},
            "fake.dwg", "fake_out", apply_staged=_fake_apply_staged(entity))
        self.assertEqual(result["status"], cad_op_gate.STATUS_FAIL)
        self.assertEqual(result["exit_code"], cad_op_gate.EXIT_FAIL)

    def test_apply_staged_not_implemented_degrades_truthfully(self):
        result = probe.probe_roundtrip(
            "create_line", {"start": [0, 0, 0], "end": [100, 0, 0], "layer": "DIM"},
            "fake.dwg", "fake_out",
            apply_staged=_fake_apply_staged(
                {}, status="not_implemented", reason="run_job.run_router_cad_job unavailable"))
        self.assertEqual(result["status"], cad_op_gate.STATUS_NOT_IMPLEMENTED)
        self.assertEqual(result["exit_code"], cad_op_gate.EXIT_NOT_IMPLEMENTED)

    def test_apply_staged_blocked_is_error_not_fake_pass(self):
        result = probe.probe_roundtrip(
            "create_line", {"start": [0, 0, 0], "end": [100, 0, 0], "layer": "DIM"},
            "fake.dwg", "fake_out",
            apply_staged=_fake_apply_staged({}, status="blocked", reason="guards failed"))
        self.assertEqual(result["status"], cad_op_gate.STATUS_ERROR)
        self.assertEqual(result["exit_code"], cad_op_gate.EXIT_ERROR)

    def test_original_mutated_during_apply_is_exit_5(self):
        entity = {"handle": "9F1", "dxf_name": "LINE", "layer": "DIM",
                  "geometry": {"kind": "line", "start": [0.0, 0.0, 0.0], "end": [100.0, 0.0, 0.0]}}
        result = probe.probe_roundtrip(
            "create_line", {"start": [0, 0, 0], "end": [100, 0, 0], "layer": "DIM"},
            "fake.dwg", "fake_out",
            apply_staged=_fake_apply_staged(entity, original_unchanged=False))
        self.assertEqual(result["status"], cad_op_gate.STATUS_ORIGINAL_MUTATED)
        self.assertEqual(result["exit_code"], cad_op_gate.EXIT_ORIGINAL_MUTATED)

    def test_matching_ellipse_roundtrip_is_exit_0(self):
        entity = {"handle": "9F3", "dxf_name": "ELLIPSE", "layer": "0",
                  "geometry": {"kind": "ellipse", "center": [1.0, 2.0, 0.0],
                              "normal": [0.0, 0.0, 1.0], "major_axis": [3.0, 0.0, 0.0],
                              "radius_ratio": 0.5, "start_angle": 0.0,
                              "end_angle": 6.283185307179586}}
        result = probe.probe_roundtrip(
            "create_ellipse",
            {"center": [1, 2, 0], "normal": [0, 0, 1], "major_axis": [3, 0, 0],
             "radius_ratio": 0.5, "start_angle": 0.0, "end_angle": 6.283185307179586,
             "layer": "0"},
            "fake.dwg", "fake_out", apply_staged=_fake_apply_staged(entity))
        self.assertEqual(result["status"], cad_op_gate.STATUS_OK)
        self.assertEqual(result["exit_code"], cad_op_gate.EXIT_OK)
        self.assertEqual(result["native_op"], "write.entity.ellipse")

    def test_matching_point_roundtrip_is_exit_0(self):
        entity = {"handle": "9F4", "dxf_name": "POINT", "layer": "0",
                  "geometry": {"kind": "point", "position": [5.0, 6.0, 0.0]}}
        result = probe.probe_roundtrip(
            "create_point", {"position": [5, 6, 0], "layer": "0"},
            "fake.dwg", "fake_out", apply_staged=_fake_apply_staged(entity))
        self.assertEqual(result["status"], cad_op_gate.STATUS_OK)
        self.assertEqual(result["exit_code"], cad_op_gate.EXIT_OK)
        self.assertEqual(result["native_op"], "write.entity.point")

    def test_matching_ray_roundtrip_is_exit_0(self):
        entity = {"handle": "9F5", "dxf_name": "RAY", "layer": "0",
                  "geometry": {"kind": "ray", "base_point": [1.0, 1.0, 0.0],
                              "unit_dir": [0.6, 0.8, 0.0]}}
        result = probe.probe_roundtrip(
            "create_ray", {"base": [1, 1, 0], "direction": [3, 4, 0], "layer": "0"},
            "fake.dwg", "fake_out", apply_staged=_fake_apply_staged(entity))
        self.assertEqual(result["status"], cad_op_gate.STATUS_OK)
        self.assertEqual(result["exit_code"], cad_op_gate.EXIT_OK)
        self.assertEqual(result["native_op"], "write.entity.ray")

    def test_matching_xline_roundtrip_is_exit_0(self):
        entity = {"handle": "9F6", "dxf_name": "XLINE", "layer": "0",
                  "geometry": {"kind": "xline", "base_point": [2.0, 3.0, 0.0],
                              "unit_dir": [0.0, 1.0, 0.0]}}
        result = probe.probe_roundtrip(
            "create_xline", {"base": [2, 3, 0], "direction": [0, 5, 0], "layer": "0"},
            "fake.dwg", "fake_out", apply_staged=_fake_apply_staged(entity))
        self.assertEqual(result["status"], cad_op_gate.STATUS_OK)
        self.assertEqual(result["exit_code"], cad_op_gate.EXIT_OK)
        self.assertEqual(result["native_op"], "write.entity.xline")

    def test_matching_dimension_roundtrip_is_exit_0(self):
        entity = {"handle": "9F4", "dxf_name": "DIMENSION", "layer": "0",
                  "dim_block_handle": "7A1", "dim_block_name": "*D1",
                  "geometry": {"kind": "dimension", "xline1_point": [0.0, 0.0, 0.0],
                              "xline2_point": [100.0, 0.0, 0.0],
                              "dim_line_point": [100.0, 20.0, 0.0],
                              "rotation": 0.0, "measurement": 100.0}}
        result = probe.probe_roundtrip(
            "create_dimension",
            {"xline1": [0, 0, 0], "xline2": [100, 0, 0], "dim_line": [50, 20, 0],
             "rotation": 0.0, "layer": "0"},
            "fake.dwg", "fake_out", apply_staged=_fake_apply_staged(entity))
        self.assertEqual(result["status"], cad_op_gate.STATUS_OK)
        self.assertEqual(result["exit_code"], cad_op_gate.EXIT_OK)
        self.assertEqual(result["native_op"], "write.entity.dim.rotated")

    def test_unbuildable_expected_ir_is_exit_3_even_if_natively_wired(self):
        import patch_ops
        self.assertIn("create_mpolygon", patch_ops.NATIVE_WRITE_OP_MAP,
                     "fixture premise: create_mpolygon must genuinely be natively wired today")

        def _must_not_be_called(patch, dwg_path, out_dir):
            raise AssertionError("apply_staged must never be called without expected-entity ground truth")

        result = probe.probe_roundtrip(
            "create_mpolygon", {}, "fake.dwg", "fake_out",
            apply_staged=_must_not_be_called)
        self.assertEqual(result["status"], cad_op_gate.STATUS_NOT_IMPLEMENTED)
        self.assertEqual(result["exit_code"], cad_op_gate.EXIT_NOT_IMPLEMENTED)


class TestTaggedRecordDiff(unittest.TestCase):
    def test_empty_diff_when_all_fields_match(self):
        expected = [{"tag": "A", "value": "1"}, {"tag": "B", "value": "2"}]
        actual = [{"tag": "A", "value": "1"}, {"tag": "B", "value": "2"}]
        self.assertEqual(probe._tagged_record_diff(expected, actual, ("value",)), {})

    def test_mismatched_field_reported_by_tag(self):
        expected = [{"tag": "A", "value": "1"}]
        actual = [{"tag": "A", "value": "WRONG"}]
        self.assertEqual(probe._tagged_record_diff(expected, actual, ("value",)), {"A": ["value"]})

    def test_missing_tag_reported_as_missing(self):
        expected = [{"tag": "A", "value": "1"}, {"tag": "B", "value": "2"}]
        actual = [{"tag": "A", "value": "1"}]
        self.assertEqual(probe._tagged_record_diff(expected, actual, ("value",)), {"B": ["__missing__"]})

    def test_unlisted_field_not_compared(self):
        expected = [{"tag": "A", "value": "1", "extra": "whatever"}]
        actual = [{"tag": "A", "value": "1", "extra": "different"}]
        self.assertEqual(probe._tagged_record_diff(expected, actual, ("value",)), {})


def _fake_apply_staged_insert_attributes(*, attdef_records, insert_attributes,
                                        block_name="AUTOCAD_MCP_ATTR_BLOCK",
                                        status="ok", reason=None, original_unchanged=True):
    def _fn(patch, dwg_path, out_dir):
        pre_ir = {"schema": IR_SCHEMA_ID, "entities": [], "block_definitions": []}
        post_ir = {
            "schema": IR_SCHEMA_ID,
            "block_definitions": [{
                "handle": "1BB", "name": block_name, "def_entities": attdef_records,
            }],
            "entities": [{
                "handle": "9FA", "dxf_name": "INSERT", "layer": "0",
                "geometry": {"kind": "block_reference", "block_name": block_name,
                            "position": [50.0, 25.0, 0.0], "scale": [2.0, 2.0, 1.0],
                            "rotation": 0.7853981633974483, "attributes": insert_attributes},
            }],
        }
        envelope = {"status": status}
        if reason is not None:
            envelope["reason"] = reason
        measured = patch_conditions.evaluate(
            patch["postconditions"], pre_ir=pre_ir, current_ir=post_ir)
        failed = [c for c in measured if c["status"] != "pass"]
        if status == "ok" and failed:
            envelope = {"status": "partial", "reason": patch_conditions.describe(failed)}
        elif status == "ok":
            envelope["original_unchanged"] = {"unchanged": original_unchanged}
            envelope["pre_ir"] = pre_ir
            envelope["post_ir"] = post_ir
            envelope["staged_output"] = os.path.join(out_dir, "staged_output.dwg")
        return envelope
    return _fn


class TestProbeInsertAttributesRoundtrip(unittest.TestCase):
    def _attdefs(self):
        return [
            {"tag": "PART_NO", "prompt": "Enter part number", "text": "PN-0000",
             "height": 2.5, "position": [0.0, 0.0, 0.0]},
            {"tag": "부품명", "prompt": "부품명을 입력하세요", "text": "기본부품",
             "height": 3.0, "position": [0.0, -5.0, 0.0], "invisible": True},
        ]

    def _attributes(self):
        return [
            {"tag": "PART_NO", "value": "BRK-2048"},
            {"tag": "부품명", "value": "브라켓-A"},
        ]

    def _matching_geometry_records(self, attdefs):
        out = []
        for ad in attdefs:
            out.append({
                "kind": "attribute", "tag": ad["tag"], "prompt": ad.get("prompt", ""),
                "text": ad.get("text", ""), "height": ad.get("height", 1.0),
                "position": ad.get("position", [0.0, 0.0, 0.0]),
                "constant": bool(ad.get("constant", False)),
                "invisible": bool(ad.get("invisible", False)),
                "verifiable": bool(ad.get("verifiable", False)),
                "preset": bool(ad.get("preset", False)),
            })
        return out

    def _attdef_records(self, attdefs):
        return [{"handle": "1A%d" % i, "dxf_name": "ATTDEF", "layer": "0", "geometry": g}
               for i, g in enumerate(self._matching_geometry_records(attdefs))]

    def test_matching_attdefs_and_attributes_is_ok(self):
        import patch_ops
        attdefs, attributes = self._attdefs(), self._attributes()
        fake = _fake_apply_staged_insert_attributes(
            attdef_records=self._attdef_records(attdefs), insert_attributes=attributes)
        result = probe.probe_insert_attributes_roundtrip(
            "fake.dwg", "fake_out", attdefs=attdefs, attributes=attributes,
            apply_staged=fake, patch_ops_mod=patch_ops)
        self.assertEqual(result["attdef_diff"], {})
        self.assertEqual(result["attribute_diff"], {})
        self.assertEqual(result["status"], cad_op_gate.STATUS_OK)
        self.assertEqual(result["exit_code"], cad_op_gate.EXIT_OK)

    def test_wrong_attribute_value_is_fail(self):
        import patch_ops
        attdefs, attributes = self._attdefs(), self._attributes()
        wrong_attributes = [dict(attributes[0]), {"tag": attributes[1]["tag"], "value": "WRONG"}]
        fake = _fake_apply_staged_insert_attributes(
            attdef_records=self._attdef_records(attdefs), insert_attributes=wrong_attributes)
        result = probe.probe_insert_attributes_roundtrip(
            "fake.dwg", "fake_out", attdefs=attdefs, attributes=attributes,
            apply_staged=fake, patch_ops_mod=patch_ops)
        self.assertEqual(result["attribute_diff"], {attributes[1]["tag"]: ["value"]})
        self.assertEqual(result["status"], cad_op_gate.STATUS_FAIL)
        self.assertEqual(result["exit_code"], cad_op_gate.EXIT_FAIL)

    def test_wrong_attdef_field_is_fail(self):
        import patch_ops
        attdefs, attributes = self._attdefs(), self._attributes()
        records = self._attdef_records(attdefs)
        records[0]["geometry"]["height"] = 999.0
        fake = _fake_apply_staged_insert_attributes(attdef_records=records, insert_attributes=attributes)
        result = probe.probe_insert_attributes_roundtrip(
            "fake.dwg", "fake_out", attdefs=attdefs, attributes=attributes,
            apply_staged=fake, patch_ops_mod=patch_ops)
        self.assertEqual(result["attdef_diff"], {attdefs[0]["tag"]: ["height"]})
        self.assertEqual(result["status"], cad_op_gate.STATUS_FAIL)

    def test_missing_block_definition_is_hollow(self):
        import patch_ops
        attdefs, attributes = self._attdefs(), self._attributes()
        fake = _fake_apply_staged_insert_attributes(
            attdef_records=[], insert_attributes=attributes, block_name="SOME_OTHER_BLOCK")
        result = probe.probe_insert_attributes_roundtrip(
            "fake.dwg", "fake_out", attdefs=attdefs, attributes=attributes,
            apply_staged=fake, patch_ops_mod=patch_ops)
        self.assertEqual(result["status"], cad_op_gate.STATUS_HOLLOW)
        self.assertEqual(result["exit_code"], cad_op_gate.EXIT_HOLLOW)

    def test_not_wired_op_is_exit_3_before_any_apply_staged_call(self):
        def _must_not_be_called(patch, dwg_path, out_dir):
            raise AssertionError("apply_staged must never be called without every required op wired")
        result = probe.probe_insert_attributes_roundtrip(
            "fake.dwg", "fake_out", patch_ops_mod=object(), apply_staged=_must_not_be_called)
        self.assertEqual(result["status"], cad_op_gate.STATUS_NOT_IMPLEMENTED)
        self.assertEqual(result["exit_code"], cad_op_gate.EXIT_NOT_IMPLEMENTED)


if __name__ == "__main__":
    unittest.main(verbosity=2)
