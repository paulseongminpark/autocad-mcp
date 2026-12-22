#!/usr/bin/env python3
from __future__ import annotations

import importlib
import os

from places import LAB
_TOOLS_DIR = str(LAB)
_TOOLS_DIR = os.path.normpath(_TOOLS_DIR)

frc = importlib.import_module("full_roundtrip_capstone")


def _entity(dxf, kind, handle="1"):
    return {"handle": handle, "dxf_name": dxf, "layer": "0", "geometry": {"kind": kind}}


def test_per_kind_limit_keeps_first_n_per_kind_in_input_order():
    ir = {"entities": [
        _entity("LINE", "line", handle="L1"),
        _entity("CIRCLE", "circle", handle="C1"),
        _entity("LINE", "line", handle="L2"),
        _entity("LINE", "line", handle="L3"),
        _entity("CIRCLE", "circle", handle="C2"),
    ]}
    filtered = frc.filter_ir_to_certified(ir, per_kind_limit=2)
    handles = [e["handle"] for e in filtered["entities"]]
    assert handles == ["L1", "C1", "L2", "C2"]


def test_limit_caps_globally_across_mixed_kinds():
    ir = {"entities": [
        _entity("LINE", "line", handle="L1"),
        _entity("CIRCLE", "circle", handle="C1"),
        _entity("TEXT", "text", handle="T1"),
        _entity("LINE", "line", handle="L2"),
        _entity("CIRCLE", "circle", handle="C2"),
    ]}
    filtered = frc.filter_ir_to_certified(ir, limit=3)
    handles = [e["handle"] for e in filtered["entities"]]
    assert handles == ["L1", "C1", "T1"]


def test_kind_certified_elsewhere_but_wrong_dxf_pairing_excluded():
    assert ("LINE", "circle") not in frc.CERTIFIED_BUCKETS
    assert "circle" in frc.CERTIFIED_KINDS
    ir = {"entities": [_entity("LINE", "circle"), _entity("CIRCLE", "circle")]}
    filtered = frc.filter_ir_to_certified(ir)
    pairs = [(e["dxf_name"], e["geometry"]["kind"]) for e in filtered["entities"]]
    assert pairs == [("CIRCLE", "circle")]


def test_non_dict_entities_skipped_without_exception():
    ir = {"entities": [None, "not-a-dict", 42, _entity("LINE", "line")]}
    filtered = frc.filter_ir_to_certified(ir)
    assert len(filtered["entities"]) == 1
    assert filtered["entities"][0]["dxf_name"] == "LINE"


def test_input_ir_and_its_entities_list_are_not_mutated():
    original_entities = [_entity("LINE", "line"), _entity("HATCH", "hatch")]
    ir = {"entities": original_entities, "schema": "dwg_graph_ir.v1"}
    filtered = frc.filter_ir_to_certified(ir, limit=1)
    assert filtered is not ir
    assert ir["entities"] is original_entities
    assert len(ir["entities"]) == 2
    assert ir["entities"][1]["dxf_name"] == "HATCH"


def test_empty_entities_yields_empty_result_and_preserves_other_keys():
    ir = {"entities": [], "schema": "dwg_graph_ir.v1", "source_path": "x.dwg"}
    filtered = frc.filter_ir_to_certified(ir)
    assert filtered["entities"] == []
    assert filtered["schema"] == "dwg_graph_ir.v1"
    assert filtered["source_path"] == "x.dwg"
