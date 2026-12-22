from __future__ import annotations

import ir_to_patch
from patch_ops import blocks as patch_blocks


def _line_ent(handle):
    return {"handle": handle, "layer": "0",
            "geometry": {"kind": "line", "start": [0, 0, 0], "end": [1, 0, 0]}}


def _blockref_ent(handle, name):
    return {"handle": handle, "layer": "0",
            "geometry": {"kind": "block_reference", "block_name": name,
                         "position": [0, 0, 0], "scale": [1, 1, 1],
                         "rotation": 0.0}}


def _sweep_ir():
    return {
        "schema": "autocad_mcp.dwg_graph_ir.v1",
        "entities": [_blockref_ent("E1", "USED")],
        "block_definitions": [
            {"name": "USED", "def_entities": [_line_ent("U1")]},
            {"name": "ORPHAN", "def_entities": [_line_ent("O1")]},
            {"name": "*D42", "def_entities": [_line_ent("D1")]},
        ],
    }


def _created_block_names(patch):
    return [op["args"].get("name") or op["args"].get("block_name")
            for op in patch["operations"]
            if op.get("operation") == "create_block"]


def test_orphan_defs_are_swept_after_entity_stream():
    patch, deferred = ir_to_patch.build_patch_from_ir(
        _sweep_ir(), {"staged_path": "", "original_path": ""}, "test", None)
    created = _created_block_names(patch)
    assert "USED" in created
    assert "ORPHAN" in created


def test_sweep_never_emits_dim_caches():
    patch, _deferred = ir_to_patch.build_patch_from_ir(
        _sweep_ir(), {"staged_path": "", "original_path": ""}, "test", None)
    created = _created_block_names(patch)
    assert not any(str(name).startswith("*D") or "ANON_D42" in str(name)
                   for name in created)


def test_kind_filtered_runs_stay_partial_no_sweep():
    patch, _deferred = ir_to_patch.build_patch_from_ir(
        _sweep_ir(), {"staged_path": "", "original_path": ""}, "test",
        {"line"})
    assert "ORPHAN" not in _created_block_names(patch)


def _lw_geometry(z_values):
    return {
        "kind": "lwpolyline",
        "closed": False,
        "vertices": [
            {"point": [float(i), float(i) * 2.0, z], "bulge": 0.0}
            for i, z in enumerate(z_values)
        ],
    }


def _lw_op(g):
    ent = {"handle": "L1", "layer": "0", "geometry": g}
    return patch_blocks._def_entity_append_op("W", ent)


def test_lwpolyline_common_vertex_z_rides_as_elevation():
    op = _lw_op(_lw_geometry([0.4010621945564553] * 4))
    entity = op["args"]["entity"]
    assert entity["kind"] == "lwpolyline"
    assert entity["elevation"] == 0.4010621945564553


def test_lwpolyline_zero_z_carries_no_elevation_key():
    op = _lw_op(_lw_geometry([0.0] * 4))
    assert "elevation" not in op["args"]["entity"]


def test_lwpolyline_mixed_z_fails_safe_to_no_carry():
    op = _lw_op(_lw_geometry([0.4, 0.4, 0.5, 0.4]))
    assert "elevation" not in op["args"]["entity"]
