#!/usr/bin/env python3
# -*- coding: utf-8 -*-
from __future__ import annotations

import math


from patch_ops import blocks as patch_ops_blocks  # noqa: E402


def _pattern_definitions() -> list[dict]:
    return [
        {
            "angle": math.pi / 2.0,
            "base": [0.0, 1.25],
            "offset": [-2.5, 0.0],
            "dashes": [0.5, -0.25, 0.0],
        },
        {
            "angle": math.pi / 6.0,
            "base": [2.0, -3.0],
            "offset": [0.0, 4.7625],
            "dashes": [-1.25, 0.625],
        },
    ]


def _custom_hatch(*, pattern_name: str = "H3", pattern_definitions=None) -> dict:
    geometry = {
        "kind": "hatch",
        "normal": [0.0, 0.0, 1.0],
        "elevation": 0.0,
        "pattern_angle": 0.0,
        "pattern_scale": 1.0,
        "pattern_type": 1.0,
        "hatch_style": 1.0,
        "loop_count": 1.0,
        "pattern_name": pattern_name,
        "pattern_double": False,
        "is_solid_fill": False,
        "is_associative": False,
        "is_gradient": False,
        "loops": [{
            "index": 0,
            "loop_type": 7,
            "closed": True,
            "status": "ok",
            "vertices": [
                {"point": [0.0, 0.0], "bulge": 0.0},
                {"point": [1.0, 0.0], "bulge": 0.0},
                {"point": [1.0, 1.0], "bulge": 0.0},
            ],
        }],
    }
    if pattern_definitions is not None:
        geometry["pattern_definitions"] = pattern_definitions
    return {"handle": "H1", "layer": "0", "geometry": geometry}


def test_custom_hatch_with_pattern_definitions_emits_and_without_still_defers():
    definitions = _pattern_definitions()
    emitted = patch_ops_blocks._def_entity_append_op(
        "BLK",
        _custom_hatch(pattern_name="H3", pattern_definitions=definitions),
    )
    assert emitted is not None
    assert emitted["args"]["entity"]["pattern_definitions"] == definitions

    missing = _custom_hatch(pattern_name="H3")
    assert patch_ops_blocks._def_entity_append_op("BLK", missing) is None
    assert "custom hatch pattern replay pending .pat synthesis" in (
        patch_ops_blocks._def_entity_append_reason(missing)
    )

    empty = _custom_hatch(pattern_name="H3", pattern_definitions=[])
    assert patch_ops_blocks._def_entity_append_op("BLK", empty) is None
