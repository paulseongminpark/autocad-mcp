#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""P3 assoc-relink arc (R4v) contract tests.

Covers op emission (patch_ops.blocks) and stream placement (ir_to_patch) of
write.block.relink_hatch_assoc.
"""

from __future__ import annotations


import ir_to_patch
from patch_ops import blocks as patch_blocks  # noqa: E402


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


# ---- patch_ops.blocks: op emission ------------------------------------------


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


# ---- ir_to_patch: stream placement -------------------------------------------


def test_relink_ops_are_stream_tail():
    patch, deferred = ir_to_patch.build_patch_from_ir(
        _ir_with_assoc_def(), {"path": "x.dwg"}, "p-test")

    ops = patch["operations"]
    relinks = [op for op in ops if op["operation"] == "relink_hatch_assoc"]
    assert len(relinks) == 1
    assert ops[-1]["operation"] == "relink_hatch_assoc"
    assert relinks[0]["args"]["hatch_handle"] == "1BD8"
    # every append precedes every relink
    last_append = max(i for i, op in enumerate(ops)
                      if op["operation"] != "relink_hatch_assoc")
    first_relink = min(i for i, op in enumerate(ops)
                       if op["operation"] == "relink_hatch_assoc")
    assert last_append < first_relink


# ---- patch_engine: resolver passthrough + translation ------------------------


# ---- patch_batch_planner: relink barrier --------------------------------------


# ---- registry lockstep ---------------------------------------------------------
