#!/usr/bin/env python3

from __future__ import annotations


import ir_to_patch
from patch_ops import blocks as patch_blocks


def _assoc_hatch(handle, srcs):
    return {
        "handle": handle,
        "dxf_name": "HATCH",
        "layer": "L1",
        "geometry": {
            "kind": "hatch",
            "pattern_name": "SOLID",
            "is_solid_fill": True,
            "is_associative": True,
            "assoc_source_handles": srcs,
            "normal": [0.0, 0.0, 1.0],
            "loops": [
                {"loop_type": 0,
                 "vertices": [[0.0, 0.0], [1.0, 0.0], [1.0, 1.0], [0.0, 1.0]]}
                for _ in srcs
            ],
        },
    }


def _boundary_lw(handle):
    return {
        "handle": handle,
        "dxf_name": "LWPOLYLINE",
        "layer": "L1",
        "geometry": {
            "kind": "lwpolyline",
            "vertices": [[0.0, 0.0, 0.0], [1.0, 0.0, 0.0], [1.0, 1.0, 0.0]],
            "closed": True,
        },
    }


def _ir_with_assoc_def():
    return {
        "schema": "autocad_mcp.dwg_graph_ir.v1",
        "entities": [
            {"handle": "FF1", "dxf_name": "INSERT", "layer": "0",
             "geometry": {"kind": "block_reference", "block_name": "DEF_A",
                          "position": [0.0, 0.0, 0.0], "scale": [1.0, 1.0, 1.0],
                          "rotation": 0.0}},
        ],
        "block_definitions": [
            {"name": "DEF_A", "handle": "D1", "def_entities": [
                _boundary_lw("1BD9"),
                _assoc_hatch("1BD8", [["1BD9"]]),
            ]},
        ],
    }


def test_relink_ops_emitted_for_assoc_hatch_with_sources():
    block_def = {"name": "DEF_A", "def_entities": [
        _boundary_lw("1BD9"), _assoc_hatch("1BD8", [["1BD9"]])]}

    ops = patch_blocks.relink_hatch_assoc_ops(block_def)

    assert len(ops) == 1
    op = ops[0]
    assert op["operation"] == "relink_hatch_assoc"
    assert op["args"]["hatch_handle"] == "1BD8"
    assert op["args"]["loops_source_handles"] == [["1BD9"]]
    assert op["source"] == {"handle": "1BD8"}


def test_relink_ops_skip_nonassoc_and_sourceless():
    plain = _assoc_hatch("AA10", [["AA11"]])
    plain["geometry"]["is_associative"] = False
    empty = _assoc_hatch("AA20", [])
    empty_loops = _assoc_hatch("AA30", [[]])
    block_def = {"name": "DEF_B", "def_entities": [plain, empty, empty_loops]}

    assert patch_blocks.relink_hatch_assoc_ops(block_def) == []


def test_append_op_carries_census_source_handle():
    op = patch_blocks._def_entity_append_op("DEF_A", _boundary_lw("1BD9"))

    assert op is not None
    assert op["source"] == {"handle": "1BD9"}


def test_relink_ops_are_stream_tail():
    patch, deferred = ir_to_patch.build_patch_from_ir(
        _ir_with_assoc_def(), {"path": "x.dwg"}, "p-test")

    ops = patch["operations"]
    relinks = [op for op in ops if op["operation"] == "relink_hatch_assoc"]
    assert len(relinks) == 1
    assert ops[-1]["operation"] == "relink_hatch_assoc"
    assert relinks[0]["args"]["hatch_handle"] == "1BD8"
    last_append = max(i for i, op in enumerate(ops)
                      if op["operation"] != "relink_hatch_assoc")
    first_relink = min(i for i, op in enumerate(ops)
                       if op["operation"] == "relink_hatch_assoc")
    assert last_append < first_relink


def _relinks_and_deferred(def_entities):
    ir = _ir_with_assoc_def()
    ir["block_definitions"][0]["def_entities"] = def_entities
    patch, deferred = ir_to_patch.build_patch_from_ir(ir, {"path": "x.dwg"}, "p-test")
    return [op for op in patch["operations"] if op["operation"] == "relink_hatch_assoc"], deferred


def test_a_hatch_that_is_not_rebuilt_is_not_relinked():
    gradient = _assoc_hatch("1BD8", [["1BD9"]])
    gradient["geometry"]["is_gradient"] = True
    relinks, deferred = _relinks_and_deferred([
        _boundary_lw("1BD9"), gradient, _boundary_lw("1BE1"), _assoc_hatch("1BE0", [["1BE1"]])])

    assert [op["args"]["hatch_handle"] for op in relinks] == ["1BE0"]
    assert [op["step_id"] for op in relinks] == ["rl0"]
    assert [(d["handle"], d["kind"]) for d in deferred] == [("1BD8", "hatch")]


def test_a_hatch_whose_boundary_is_not_rebuilt_loses_its_association_and_says_so():
    boundary = {"handle": "1BD9", "dxf_name": "ATTDEF", "layer": "L1",
                "geometry": {"kind": "attribute", "position": [0.0, 0.0, 0.0]}}
    relinks, deferred = _relinks_and_deferred([boundary, _assoc_hatch("1BD8", [["1BD9"]])])

    assert relinks == []
    assert [(d["handle"], d["kind"]) for d in deferred] == [
        ("1BD9", "attribute"), ("1BD8", "hatch_association")]
    assert deferred[-1]["reason"] == "boundary not rebuilt: 1BD9"
