from __future__ import annotations

import hashlib

import copy_from_source
import full_roundtrip_capstone as capstone
import ir_to_patch
from places import ROOT

_DRAWING = ROOT / "tests" / "fixtures" / "ole_and_shapes.dwg"
SOURCE = {"original_path": str(_DRAWING), "sha256": hashlib.sha256(_DRAWING.read_bytes()).hexdigest()}


def _ent(handle, kind, owner="1F", space="model", **more):
    return {"handle": handle, "dxf_name": kind.upper(), "layer": "0", "owner_handle": owner, "space": space,
            "geometry": {"kind": kind}, **more}


def _ir(entities=(), blocks=(), source=SOURCE):
    return {"source": source, "entities": list(entities), "block_definitions": list(blocks),
            "symbol_tables": {"block_table_records": [{"handle": "1F", "name": "*Model_Space"},
                                                      {"handle": "58", "name": "*Paper_Space"},
                                                      {"handle": "5D", "name": "*Paper_Space0"}]}}


def _patch(ir):
    patch, deferred = ir_to_patch.build_patch_from_ir(ir, {}, "t")
    return patch["operations"], deferred


def test_what_the_ir_cannot_describe_is_copied_from_its_drawing_in_one_operation():
    extruded = _ent("D", "unsupported", **{"class": "AcDbExtrudedSurface"})
    ops, deferred = _patch(_ir(
        [_ent("A", "region"), _ent("B", "ole2frame", "58", "paper")],
        [{"name": "SHEET", "handle": "9", "def_entities": [_ent("C", "ole2frame"), extruded]}]))
    assert deferred == []
    assert [op["operation"] for op in ops] == ["create_block", "copy_from_drawing"]
    assert ops[-1]["args"] == {"path": SOURCE["original_path"], "sha256": SOURCE["sha256"], "objects": [
        {"block_name": "", "handles": ["A"]}, {"block_name": "*Paper_Space", "handles": ["B"]},
        {"block_name": "SHEET", "handles": ["C", "D"]}]}


def test_what_its_fields_cannot_redraw_is_copied_as_well():
    cut = _ent("A", "mline")
    cut["geometry"].update(vertices=[{"point": [0, 0, 0]}, {"point": [5, 0, 0]}], style="Standard", redrawable=False)
    ops, deferred = _patch(_ir([cut]))
    assert deferred == [] and [op["operation"] for op in ops] == ["copy_from_drawing"]


def test_a_drawing_without_such_objects_gets_no_copy():
    line = {"handle": "A", "layer": "0", "geometry": {"kind": "line", "start": [0, 0, 0], "end": [1, 0, 0]}}
    ops, _ = _patch(_ir([line, _ent("B", "unsupported", **{"class": "AcDbTable"})]))
    assert [op["operation"] for op in ops] == ["create_line"]


def test_an_anonymous_block_gets_the_copies_under_its_new_name():
    ops, _ = _patch(_ir(blocks=[{"name": "*U3", "handle": "9", "def_entities": [_ent("C", "region")]}]))
    assert ops[-1]["args"]["objects"] == [{"block_name": ops[0]["args"]["name"], "handles": ["C"]}]


def test_what_cannot_be_copied_is_told():
    dxf = {**SOURCE, "original_path": "C:/a/plan.DXF"}
    gone, changed = {**SOURCE, "original_path": "C:/a/plan.dwg"}, {**SOURCE, "sha256": "0" * 64}
    for ir, reason in ((_ir([_ent("A", "region")], source=gone), "gone or has changed"),
                       (_ir([_ent("A", "region")], source=changed), "gone or has changed"),
                       (_ir([_ent("A", "ole2frame")], source=dxf), "DXF"),
                       (_ir([_ent("A", "region")], source={}), "does not name the drawing"),
                       (_ir([_ent("A", "region", "5D", "paper")]), "layout")):
        ops, [told] = _patch(ir)
        assert (ops, told["handle"]) == ([], "A") and reason in told["reason"]


def test_the_capstone_keeps_them_and_other_undecoded_kinds_stay_out():
    ir = _ir([_ent("A", "region"), _ent("B", "ole2frame"), _ent("C", "unsupported", **{"class": "AcDbTable"})])
    assert [e["handle"] for e in capstone.filter_ir_to_certified(ir)["entities"]] == ["A", "B"]
    assert [e["handle"] for e in capstone.filter_ir_to_certified(ir, kinds={"region"})["entities"]] == ["A"]
    assert capstone.classify_entity_bucket("REGION", "region") == "copied_from_source"


def test_a_drawing_rebuilt_as_dxf_gets_the_copies_afterwards():
    patch, deferred = copy_from_source.build_patch(
        _ir([_ent("A", "region")], [{"name": "*U3", "handle": "9", "def_entities": [_ent("C", "ole2frame")]}]), "C:/b/rebuilt.dwg")
    assert deferred == []
    assert patch["target_dwg"]["original_path"] == "C:/b/rebuilt.dwg" and patch["target_dwg"]["staged_path"]
    assert patch["operations"][0]["args"]["objects"] == [
        {"block_name": "", "handles": ["A"]}, {"block_name": "*U3", "handles": ["C"]}]
