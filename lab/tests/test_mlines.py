from __future__ import annotations

import ezdxf

import ir_to_patch
from build_from_ir import build_dxf_from_ir
from patch_ops import mlines

STYLE = {"handle": "7", "name": "WALL", "description": "two lines", "filled": True, "fill_color_index": 9,
         "show_miters": False, "start_angle": 1.0, "end_angle": 2.0, "start_square_cap": True,
         "start_round_cap": False, "start_inner_arcs": False, "end_square_cap": False, "end_round_cap": True,
         "end_inner_arcs": False,
         "elements": [{"offset": 1.5, "color_index": 1, "linetype": "GAPS"},
                      {"offset": -0.5, "color_index": 256, "linetype": "ByLayer"}]}
SHAPE = {"closed": True, "style": "WALL", "justification": 1, "normal": [0.0, 0.0, 1.0],
         "start_caps": False, "end_caps": True}


def _mline(handle="A", **geometry):
    return {"handle": handle, "dxf_name": "MLINE", "class": "AcDbMline", "layer": "W", "space": "model",
            "geometry": {"kind": "mline", "vertices": [{"point": [0, 0, 0]}, {"point": [5, 0, 0]}, {"point": [5, 9, 0]}],
                         "style_scale": 2.5, **SHAPE, **geometry}}


def _ir(entities, blocks=()):
    return {"entities": list(entities), "block_definitions": list(blocks), "symbol_tables": {
        "mline_styles": [STYLE], "linetypes": [{"name": "GAPS", "dash_lengths": [3, -1], "pattern_length": 4},
                                               {"name": "UNUSED", "dash_lengths": [1, -1]}]}}


def _patch(ir):
    patch, deferred = ir_to_patch.build_patch_from_ir(ir, {}, "t")
    return patch["operations"], deferred


def test_a_multiline_is_redrawn_after_its_linetype_and_style():
    ops, deferred = _patch(_ir([_mline()]))
    assert deferred == []
    assert [op["operation"] for op in ops] == ["create_linetype", "create_mlinestyle", "create_mline"]
    assert ops[0]["args"] == {"name": "GAPS", "dash_lengths": [3, -1]}
    assert ops[1]["args"] == {k: v for k, v in STYLE.items() if k != "handle"}
    assert ops[2]["args"] == {"points": [[0, 0, 0], [5, 0, 0], [5, 9, 0]], "scale": 2.5, "layer": "W", **SHAPE}


def test_a_multiline_inside_a_block_is_redrawn_there():
    insert = {"handle": "C", "layer": "0", "geometry": {
        "kind": "block_reference", "block_name": "B", "position": [0, 0, 0], "scale": [1, 1, 1], "rotation": 0}}
    ops, deferred = _patch(_ir([insert], [{"name": "B", "handle": "B", "def_entities": [_mline()]}]))
    assert deferred == []
    inside = next(op["args"] for op in ops if op["operation"] == "append_block_entity")
    assert (inside["block_name"], inside["layer"]) == ("B", "W")
    assert inside["entity"] == {"kind": "mline", "points": [[0, 0, 0], [5, 0, 0], [5, 9, 0]], "scale": 2.5, **SHAPE}


def test_a_multiline_without_its_style_is_told_and_not_dropped():
    ir = _ir([_mline(style=None)], [{"name": "B", "handle": "B", "def_entities": [_mline("D", style=None)]}])
    _, deferred = _patch(ir)
    assert [(d["handle"], d["reason"]) for d in deferred] == [("A", mlines.NOT_REBUILDABLE), ("D", mlines.NOT_REBUILDABLE)]
    _, report = build_dxf_from_ir(ir)
    assert report.skipped["mline:" + mlines.NOT_REBUILDABLE] == 2


def test_a_multiline_somebody_cut_is_told_and_not_redrawn_whole():
    ir = _ir([_mline(redrawable=False)], [{"name": "B", "handle": "B", "def_entities": [_mline("D", redrawable=False)]}])
    ops, deferred = _patch(ir)
    assert "create_mline" not in [op["operation"] for op in ops]
    assert [d["handle"] for d in deferred if d["reason"]] == ["A", "D"]
    _, report = build_dxf_from_ir(ir)
    assert report.skipped["mline:" + mlines.CUT] == 2


def test_a_dxf_holds_the_multiline_and_its_style(tmp_path):
    out = tmp_path / "rebuilt.dxf"
    _, report = build_dxf_from_ir(_ir([_mline()]), out)
    assert (report.total_added, report.total_skipped, report.total_errors) == (1, 0, 0)
    doc = ezdxf.readfile(out)
    line = doc.modelspace().query("MLINE").first
    assert (line.dxf.style_name, line.dxf.scale_factor, line.dxf.justification) == ("WALL", 2.5, 1)
    assert (line.is_closed, line.start_caps, line.end_caps, len(line)) == (True, False, True, 3)
    style = doc.mline_styles.get("WALL")
    assert [tuple(e) for e in style.elements] == [(1.5, 1, "GAPS"), (-0.5, 256, "ByLayer")]
    assert style.dxf.flags == style.FILL | style.START_SQUARE | style.END_ROUND


def test_a_color_that_dxf_cannot_hold_in_a_style_is_told():
    ir = _ir([_mline()])
    ir["symbol_tables"]["mline_styles"] = [{**STYLE, "fill_true_color": {"r": 1, "g": 2, "b": 3}}]
    _, report = build_dxf_from_ir(ir)
    assert report.skipped["mline_style:true_color_kept_as_index"] == 1
