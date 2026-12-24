#!/usr/bin/env python3
from __future__ import annotations

import unittest

import ir_to_patch
import patch_ops
from patch_ops import blocks as patch_ops_blocks


class TestBlockReferenceLiftsToCreateBlockref(unittest.TestCase):
    def test_ir_op_for_maps_block_reference_to_create_blockref(self):
        ent = {"handle": "3", "layer": "0", "class": "AcDbBlockReference",
               "geometry": {"kind": "block_reference", "block_name": "DOOR",
                           "position": [5, 5, 0], "scale": [1, 1, 1], "rotation": 0.0}}
        op = ir_to_patch._op_for(ent)
        self.assertIsNotNone(op)
        self.assertEqual(op["operation"], "create_blockref")
        self.assertNotEqual(op["operation"], "insert_block")
        self.assertEqual(op["args"]["block_name"], "DOOR")
        self.assertEqual(op["args"]["position"], {"x": 5, "y": 5, "z": 0})

    def test_create_blockref_is_a_declared_op_insert_block_is_not(self):
        self.assertIn("create_blockref", patch_ops.NATIVE_WRITE_OP_MAP)
        self.assertEqual(patch_ops.NATIVE_WRITE_OP_MAP["create_blockref"], "write.entity.blockref")
        self.assertNotIn("insert_block", patch_ops.NATIVE_WRITE_OP_MAP)


class TestPolylineFamilySplit(unittest.TestCase):
    def test_lwpolyline_unchanged(self):
        ent = {"handle": "5", "layer": "0", "class": "AcDbPolyline",
               "geometry": {"kind": "lwpolyline", "closed": True,
                           "vertices": [{"point": [0, 0], "bulge": 0.5}, [1, 1]]}}
        op = ir_to_patch._op_for(ent)
        self.assertEqual(op["operation"], "create_polyline")
        self.assertEqual(op["args"]["closed"], 1)

    def test_heavy_2d_polyline_lifts_to_deep_op_not_create_polyline(self):
        ent = {"handle": "9", "layer": "0", "class": "AcDb2dPolyline",
               "geometry": {"kind": "polyline", "closed": False, "elevation": 3.0,
                           "default_start_width": 0.1, "default_end_width": 0.2,
                           "vertices": [{"point": [0, 0, 3.0], "bulge": 0.0,
                                        "start_width": 0.1, "end_width": 0.2}]}}
        op = ir_to_patch._op_for(ent)
        self.assertEqual(op["operation"], "create_polyline2d_deep")
        self.assertNotEqual(op["operation"], "create_polyline")
        self.assertEqual(op["args"]["elevation"], 3.0)
        self.assertEqual(op["args"]["points"][0]["start_width"], 0.1)

    def test_3d_polyline_lifts_to_polyline3d(self):
        ent = {"handle": "10", "layer": "0", "class": "AcDb3dPolyline",
               "geometry": {"kind": "polyline",
                           "vertices": [{"point": [0, 0, 0]}, {"point": [1, 1, 1]}]}}
        op = ir_to_patch._op_for(ent)
        self.assertEqual(op["operation"], "create_polyline3d")
        self.assertEqual(len(op["args"]["points"]), 2)

    def test_unrecognized_class_for_polyline_kind_defers_honestly(self):
        ent = {"handle": "11", "layer": "0", "class": "AcDbSomethingElse",
               "geometry": {"kind": "polyline", "vertices": []}}
        self.assertIsNone(ir_to_patch._op_for(ent))

    def test_polyline_native_ops_are_declared(self):
        self.assertEqual(patch_ops.NATIVE_WRITE_OP_MAP.get("create_polyline2d_deep"),
                         "write.entity.polyline2d.deep")
        self.assertEqual(patch_ops.NATIVE_WRITE_OP_MAP.get("create_polyline3d"),
                         "write.entity.polyline3d")


class TestBuildPatchFromIrBlockDefDependency(unittest.TestCase):
    def test_insert_with_block_definitions_gets_create_block_preamble(self):
        ir = {
            "entities": [
                {"handle": "3", "layer": "0", "class": "AcDbBlockReference",
                 "geometry": {"kind": "block_reference", "block_name": "DOOR",
                             "position": [5, 5, 0]}},
            ],
            "block_definitions": [
                {"name": "DOOR", "handle": "1A", "def_entities": [
                    {"handle": "1B", "layer": "0",
                     "geometry": {"kind": "line", "start": [0, 0, 0], "end": [1, 0, 0]}},
                ]},
            ],
        }
        patch, deferred = ir_to_patch.build_patch_from_ir(
            ir, {"staged_path": "s", "original_path": "o"}, "t")
        op_names = [op["operation"] for op in patch["operations"]]
        self.assertEqual(op_names, ["create_block", "append_block_entity", "create_blockref"])
        self.assertEqual(deferred, [])
        self.assertEqual(patch["operations"][0]["args"]["name"], "DOOR")
        self.assertEqual(patch["operations"][2]["args"]["block_name"], "DOOR")

    def test_second_insert_of_same_block_does_not_repeat_the_preamble(self):
        ir = {
            "entities": [
                {"handle": "3", "layer": "0", "class": "AcDbBlockReference",
                 "geometry": {"kind": "block_reference", "block_name": "DOOR", "position": [0, 0, 0]}},
                {"handle": "4", "layer": "0", "class": "AcDbBlockReference",
                 "geometry": {"kind": "block_reference", "block_name": "DOOR", "position": [5, 0, 0]}},
            ],
            "block_definitions": [{"name": "DOOR", "handle": "1A", "def_entities": []}],
        }
        patch, deferred = ir_to_patch.build_patch_from_ir(
            ir, {"staged_path": "s", "original_path": "o"}, "t")
        op_names = [op["operation"] for op in patch["operations"]]
        self.assertEqual(op_names.count("create_block"), 1)
        self.assertEqual(op_names.count("create_blockref"), 2)
        self.assertEqual(len(deferred), 1)
        self.assertIn("no inlined def_entities", deferred[0]["reason"])

    def test_insert_without_block_definitions_defers_honestly_not_insert_block(self):
        ir = {
            "entities": [
                {"handle": "3", "layer": "0", "class": "AcDbBlockReference",
                 "geometry": {"kind": "block_reference", "block_name": "GHOST", "position": [0, 0, 0]}},
            ],
        }
        patch, deferred = ir_to_patch.build_patch_from_ir(
            ir, {"staged_path": "s", "original_path": "o"}, "t")
        self.assertEqual(patch["operations"], [])
        self.assertEqual(len(deferred), 1)
        self.assertEqual(deferred[0]["kind"], "block_reference")
        self.assertTrue(deferred[0].get("reason"))

    def test_def_entity_of_unsupported_kind_is_deferred_not_dropped(self):
        block_def = {"name": "MIX", "handle": "2A", "def_entities": [
            {"handle": "d1", "layer": "0",
             "geometry": {"kind": "line", "start": [0, 0, 0], "end": [1, 0, 0]}},
            {"handle": "d2", "layer": "0", "geometry": {"kind": "hatch"}},
        ]}
        ops, deferred = patch_ops_blocks.block_def_ops(block_def)
        self.assertEqual([o["operation"] for o in ops], ["create_block", "append_block_entity"])
        self.assertEqual(len(deferred), 1)
        self.assertEqual(deferred[0]["kind"], "hatch")


def test_a_rebuild_of_block_definitions_only_does_not_promise_an_entity():
    source = {"entities": [], "block_definitions": [
        {"name": "DOOR", "handle": "B1", "origin": [0.0, 0.0, 0.0], "def_entities": []}]}
    target = {"staged_path": "staged.dwg", "original_path": "input.dwg"}

    only_blocks, _ = ir_to_patch.build_patch_from_ir(source, target, "p")
    assert only_blocks["operations"]
    assert only_blocks["postconditions"] == [
        {"subject": "entity_count", "op": "delta_ge", "value": 0}]

    source["entities"] = [{"handle": "7F", "layer": "0", "geometry": {
        "kind": "line", "start": [0.0, 0.0, 0.0], "end": [1.0, 0.0, 0.0]}}]
    with_line, _ = ir_to_patch.build_patch_from_ir(source, target, "p")
    assert with_line["postconditions"][0]["value"] == 1


if __name__ == "__main__":
    unittest.main()
