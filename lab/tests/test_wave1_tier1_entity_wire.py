#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""CADOS WAVE-1 TIER-1 T1 TEST -- 8 entity write ops.

Intent (WHY): the patch ops create_arc/create_ellipse/create_mpolygon/
create_mtext/create_text/create_polyline/create_dimension/set_entity_xdata name
a native write op, and ir_to_patch round-trips the IR shape where an IR kind
exists. create_mpolygon/set_entity_xdata get no ir_to_patch case: 'mpolygon' is
not an ir_builder._EXTRACT_KIND_TO_IR_KIND value and xdata is a record-level
(non-geometry) attachment, not a creatable IR kind.

Discoverable by pytest and ``python -m unittest discover -s tests``.
"""
from __future__ import annotations

import unittest

import ir_builder  # noqa: E402
import patch_ops  # noqa: E402
from patch_ops import entities  # noqa: E402

# (patch_op, native_op, arg_keys, ir_kind-or-None)
_NEW_OPS = [
    ("create_arc", "write.entity.arc",
     ["center", "radius", "start_angle", "end_angle", "layer"], "arc"),
    ("create_ellipse", "write.entity.ellipse",
     ["center", "normal", "major_axis", "radius_ratio", "start_angle", "end_angle", "layer"], "ellipse"),
    ("create_mpolygon", "write.entity.mpolygon", ["points", "layer"], None),
    ("create_mtext", "write.entity.mtext", ["position", "text", "height", "layer"], "mtext"),
    ("create_text", "write.entity.text", ["position", "text", "height", "layer"], "text"),
    ("create_polyline", "write.entity.polyline", ["points", "closed", "layer"], "lwpolyline"),
    ("create_dimension", "write.entity.dim.rotated",
     ["xline1", "xline2", "dim_line", "dim_text", "rotation", "layer"], "dimension"),
    ("set_entity_xdata", "write.entity.set_xdata", ["app", "value"], None),
]


class TestWriteOpMapEntries(unittest.TestCase):
    """Every new patch_op resolves to its native_op."""

    def test_each_new_patch_op_is_mapped_in_entities(self):
        for patch_op, native_op, _keys, _ir in _NEW_OPS:
            with self.subTest(patch_op=patch_op):
                self.assertEqual(entities.WRITE_OP_MAP.get(patch_op), native_op)

    def test_aggregate_exposes_the_same_entries(self):
        for patch_op, native_op, _keys, _ir in _NEW_OPS:
            with self.subTest(patch_op=patch_op):
                self.assertEqual(patch_ops.NATIVE_WRITE_OP_MAP.get(patch_op), native_op)


class TestIrToPatchRoundTrip(unittest.TestCase):
    """ir_to_patch case round-trips the IR shape for the 6 IR-representable
    kinds; the 2 non-extractable ops (mpolygon/set_entity_xdata) honestly
    have none."""

    @classmethod
    def setUpClass(cls):
        cls.arg_keys_by_patch_op = {patch_op: set(keys) for patch_op, _native, keys, _ir in _NEW_OPS}

    def test_arc_round_trips(self):
        ent = {"handle": "10", "layer": "0",
               "geometry": {"kind": "arc", "center": [1.0, 2.0, 0.0], "radius": 5.0,
                            "start_angle": 0.0, "end_angle": 1.5707963267948966}}
        op = entities.ir_op_for(ent)
        self.assertEqual(op, {"operation": "create_arc",
                              "args": {"center": {"x": 1.0, "y": 2.0, "z": 0.0}, "radius": 5.0,
                                       "start_angle": 0.0, "end_angle": 1.5707963267948966,
                                       "layer": "0"}})
        self.assertIn(op["operation"], entities.WRITE_OP_MAP)

    def test_ellipse_round_trips(self):
        ent = {"handle": "11", "layer": "DIM",
               "geometry": {"kind": "ellipse", "center": [0.0, 0.0, 0.0],
                            "normal": [0.0, 0.0, 1.0], "major_axis": [3.0, 0.0, 0.0],
                            "radius_ratio": 0.5, "start_angle": 0.0, "end_angle": 6.283185307}}
        op = entities.ir_op_for(ent)
        self.assertEqual(op["operation"], "create_ellipse")
        self.assertEqual(op["args"], {"center": {"x": 0.0, "y": 0.0, "z": 0.0},
                                       "normal": {"x": 0.0, "y": 0.0, "z": 1.0},
                                       "major_axis": {"x": 3.0, "y": 0.0, "z": 0.0},
                                       "radius_ratio": 0.5, "start_angle": 0.0,
                                       "end_angle": 6.283185307, "layer": "DIM"})
        self.assertIn(op["operation"], entities.WRITE_OP_MAP)

    def test_mtext_round_trips(self):
        ent = {"handle": "12", "layer": "TXT",
               "geometry": {"kind": "mtext", "position": [1.0, 1.0, 0.0],
                            "text": "hello", "height": 3.0}}
        op = entities.ir_op_for(ent)
        self.assertEqual(op, {"operation": "create_mtext",
                              "args": {"position": {"x": 1.0, "y": 1.0, "z": 0.0},
                                       "text": "hello", "height": 3.0, "layer": "TXT"}})
        self.assertIn(op["operation"], entities.WRITE_OP_MAP)

    def test_text_case_predates_t1_but_is_only_now_wired(self):
        # ir_op_for's kind=="text" case was already forward-declared (pre-T1
        # "Tier 2" comment); T1 only completed its Axis A/B, so the operation
        # it always emitted is finally backed by a live native handler.
        ent = {"handle": "13", "layer": "0",
               "geometry": {"kind": "text", "position": [1.0, 2.0, 0.0], "text": "hi", "height": 4.0}}
        op = entities.ir_op_for(ent)
        self.assertEqual(op["operation"], "create_text")
        self.assertIn(op["operation"], entities.WRITE_OP_MAP)
        self.assertEqual(set(op["args"]), self.arg_keys_by_patch_op["create_text"])
        self.assertEqual(op["args"], {"position": {"x": 1.0, "y": 2.0, "z": 0.0},
                                       "text": "hi", "height": 4.0, "layer": "0"})

    def test_text_case_defaults_height_when_ir_omits_it(self):
        # The manifest's arg_keys prove "height" must be present; it can't
        # prove WHAT ir_op_for defaults it to (g.get("height", 2.5)) -- pin
        # that default explicitly since it is real conversion logic.
        ent = {"handle": "13b", "layer": "0",
               "geometry": {"kind": "text", "position": [0.0, 0.0, 0.0], "text": "hi"}}
        op = entities.ir_op_for(ent)
        self.assertEqual(op["args"]["height"], 2.5)

    def test_lwpolyline_case_predates_t1_but_is_only_now_wired(self):
        # vertices -> points conversion: one vertex with an explicit bulge,
        # one relying on the implicit 0.0 default -- and note points carry
        # only x/y/bulge (2D), unlike _pt()'s x/y/z used by line/circle/arc.
        ent = {"handle": "14", "layer": "0",
               "geometry": {"kind": "lwpolyline", "closed": True,
                            "vertices": [{"point": [0, 0], "bulge": 0.5}, {"point": [1, 1]}]}}
        op = entities.ir_op_for(ent)
        self.assertEqual(op["operation"], "create_polyline")
        self.assertIn(op["operation"], entities.WRITE_OP_MAP)
        self.assertEqual(set(op["args"]), self.arg_keys_by_patch_op["create_polyline"])
        self.assertEqual(op["args"], {
            "points": [{"x": 0, "y": 0, "bulge": 0.5}, {"x": 1, "y": 1, "bulge": 0.0}],
            "closed": 1, "layer": "0"})

    def test_lwpolyline_closed_flag_is_coerced_to_int_not_bool(self):
        # int(bool(...)) in ir_op_for -- closed must be 0/1, never True/False
        # (the native job arg is a C int, not a Python bool).
        ent = {"handle": "14b", "layer": "0",
               "geometry": {"kind": "lwpolyline", "closed": False,
                            "vertices": [{"point": [0, 0]}]}}
        op = entities.ir_op_for(ent)
        self.assertEqual(op["args"]["closed"], 0)
        self.assertNotIsInstance(op["args"]["closed"], bool)

    def test_lwpolyline_vertex_without_a_point_is_skipped_not_fabricated(self):
        # "if not p: continue" -- a malformed vertex is dropped, never turned
        # into a fabricated (0, 0) point.
        ent = {"handle": "14c", "layer": "0",
               "geometry": {"kind": "lwpolyline", "closed": False,
                            "vertices": [{"bulge": 0.2}, {"point": [3, 4]}]}}
        op = entities.ir_op_for(ent)
        self.assertEqual(op["args"]["points"], [{"x": 3, "y": 4, "bulge": 0.0}])

    def test_dimension_case_predates_t1_but_is_only_now_wired(self):
        # xline1_point/xline2_point/dim_line_point (IR) -> xline1/xline2/
        # dim_line (native arg names) via _pt(), plus dim_text/rotation.
        ent = {"handle": "15", "layer": "DIM",
               "geometry": {"kind": "dimension", "dim_text": "100", "rotation": 0.0,
                            "xline1_point": [0, 0, 0], "xline2_point": [10, 0, 0],
                            "dim_line_point": [5, 1, 0]}}
        op = entities.ir_op_for(ent)
        self.assertEqual(op["operation"], "create_dimension")
        self.assertIn(op["operation"], entities.WRITE_OP_MAP)
        self.assertEqual(set(op["args"]), self.arg_keys_by_patch_op["create_dimension"])
        self.assertEqual(op["args"], {
            "layer": "DIM", "dim_text": "100", "rotation": 0.0,
            "xline1": {"x": 0, "y": 0, "z": 0}, "xline2": {"x": 10, "y": 0, "z": 0},
            "dim_line": {"x": 5, "y": 1, "z": 0}})

    def test_dimension_case_defers_when_extraction_incomplete(self):
        # Tier-3 honest deferral: if ANY of the three required points is
        # missing, ir_op_for must return None, never fabricate a partial op.
        ent = {"handle": "15b", "layer": "DIM",
               "geometry": {"kind": "dimension", "dim_text": "100",
                            "xline1_point": [0, 0, 0], "xline2_point": [10, 0, 0]}}
        self.assertIsNone(entities.ir_op_for(ent))

    def test_mpolygon_has_no_ir_to_patch_case(self):
        # 'mpolygon' is not an ir_builder._EXTRACT_KIND_TO_IR_KIND value -- no
        # real IR entity ever carries this geometry.kind, so ir_op_for
        # honestly returns None rather than fabricating a case (no-fake-success).
        # This only proves the DISPATCHER has no mpolygon branch; see
        # TestMpolygonNeverProducedByIrBuilder below for the upstream half of
        # this claim (the REAL ir_builder mapping + a realistic extraction).
        ent = {"handle": "16", "layer": "0", "geometry": {"kind": "mpolygon"}}
        self.assertIsNone(entities.ir_op_for(ent))


# A realistic dwg_geometry_extract.v1 payload (mirrors test_ir_builder.py's
# _fake_extract shape -- the repo's established "real extraction fixture"
# pattern) carrying one MPOLYGON entity, as a real accoreconsole extractor
# would emit if/when it ever surfaces this DXF type.
_MPOLYGON_EXTRACT = {
    "schema": "autocad_mcp.dwg_geometry_extract.v1",
    "route": "dwg_truth_autocad",
    "extractor": "test_synthetic",
    "status": "ok",
    "source": {"dwg_name": "fake_mpolygon.dwg", "format": "dwg"},
    "summary": {"modelspace_count": 2, "entities_by_type": {"LINE": 1, "MPOLYGON": 1}},
    "entities": [
        {"handle": "200", "object_id": "o1", "type": "LINE", "layer": "0",
         "geometry": {"kind": "line",
                      "start": {"x": 0, "y": 0, "z": 0}, "end": {"x": 1, "y": 0, "z": 0}}},
        {"handle": "201", "object_id": "o2", "type": "MPOLYGON", "layer": "HATCH",
         "geometry": {"kind": "mpolygon",
                      "loops": [[{"x": 0, "y": 0}, {"x": 1, "y": 0}, {"x": 1, "y": 1}]]}},
    ],
}

_MPOLYGON_SOURCE_META = {
    "extractor": "test_synthetic", "engine_tier": "accoreconsole_lisp",
    "route": "dwg_truth_autocad", "dwg_path": "staging/golden/test/fake_mpolygon.dwg",
    "original_path": "samples/fake_mpolygon.dwg", "byte_size": 0,
}


class TestMpolygonNeverProducedByIrBuilder(unittest.TestCase):
    """The old test above only proves entities.ir_op_for's DISPATCHER has no
    'mpolygon' branch -- that alone can't back its own comment's claim that
    'no real IR entity ever carries this geometry.kind'. These two tests
    close that gap against the REAL upstream module: ir_builder is what
    actually assigns every IR entity's geometry.kind, so the claim has to be
    proven there, against the real mapping and a realistic extraction."""

    def test_mpolygon_is_not_a_reachable_ir_builder_output_kind(self):
        # Structural proof against the REAL mapping dict (not just a comment):
        # no raw extract kind can ever normalize to IR kind "mpolygon" --
        # "mpolygon" is absent from _EXTRACT_KIND_TO_IR_KIND on both sides.
        self.assertNotIn("mpolygon", ir_builder._EXTRACT_KIND_TO_IR_KIND)
        self.assertNotIn("mpolygon", ir_builder._EXTRACT_KIND_TO_IR_KIND.values())

    def test_a_real_extraction_with_an_mpolygon_entity_normalizes_to_unsupported(self):
        # Run a realistic extract containing an MPOLYGON entity through the
        # REAL build_ir_from_extract, then prove no resulting IR entity
        # carries geometry.kind == "mpolygon" anywhere in the output.
        ir = ir_builder.build_ir_from_extract(
            _MPOLYGON_EXTRACT, summary=None, source_meta=_MPOLYGON_SOURCE_META)

        kinds = [e["geometry"]["kind"] for e in ir["entities"]]
        self.assertNotIn("mpolygon", kinds)

        # The MPOLYGON entity specifically fell through to the honest
        # "unsupported" bucket -- never silently dropped, never mislabeled,
        # and correctly flagged as not decoded (no-fake-success).
        mpolygon_entity = next(e for e in ir["entities"] if e["handle"] == "201")
        self.assertEqual(mpolygon_entity["geometry"]["kind"], "unsupported")
        self.assertFalse(mpolygon_entity["source"]["decoded"])

        # And ir_op_for -- the entity write-op dispatcher -- correctly has no
        # case for what this entity actually became either.
        self.assertIsNone(entities.ir_op_for(mpolygon_entity))


class TestSetXdataNames(unittest.TestCase):
    def test_no_key_collision_in_the_aggregate_write_op_map(self):
        self.assertEqual(patch_ops.NATIVE_WRITE_OP_MAP.get("set_entity_xdata"), "write.entity.set_xdata")
        self.assertNotEqual(patch_ops.NATIVE_WRITE_OP_MAP.get("set_xdata"), "write.entity.set_xdata")


if __name__ == "__main__":
    unittest.main(verbosity=2)
