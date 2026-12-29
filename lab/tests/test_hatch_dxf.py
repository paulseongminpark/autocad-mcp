from __future__ import annotations

import io
import math

import ezdxf
import pytest

from build_from_ir import build_dxf_from_ir

SQUARE = [[0, 0], [9, 0], [9, 9], [0, 9], [0, 0]]
LINES = [{"angle": 0.0, "base": [3.0, 4.0], "offset": [0.0, 100.0], "dashes": []},
         {"angle": math.pi / 2, "base": [3.0, 4.0], "offset": [-100.0, 0.0], "dashes": [5.0, -2.0]}]


def _entity(kind, geometry, handle="1A", **more):
    return {"handle": handle, "class": "AcDbEntity", "space": "model", "layer": "0",
            "geometry": {**geometry, "kind": kind}, **more}


def _hatch(handle="1A", color=256, **geometry):
    loop = {"loop_type": 7, "closed": True, "vertices": [{"point": [*p, 0], "bulge": 0} for p in SQUARE]}
    return _entity("hatch", {"pattern_name": "SOLID", "is_solid_fill": True, "loops": [loop], **geometry},
                   handle, color_index=color)


def _edges(*edges, **loop):
    return {"loops": [{"loop_type": 1, "closed": True, "edges": [*edges], **loop}]}


def _drawn(*entities, blocks=()):
    doc, report = build_dxf_from_ir({
        "symbol_tables": {"layers": [{"name": "0", "color_index": 3}]},
        "block_definitions": [*blocks], "entities": [*entities]})
    assert not report.errors
    stream = io.StringIO()
    doc.write(stream)
    stream.seek(0)
    return list(ezdxf.read(stream).modelspace()), report


@pytest.mark.parametrize("color", (0, 4, 256))
def test_an_area_keeps_its_color(color):
    loop = {"loops": [{"vertices": [{"point": [*p, 0], "bulge": 0} for p in SQUARE]}]}
    (solid, lined, mpolygon), _ = _drawn(
        _hatch(color=color), _hatch(color=color, is_solid_fill=False, pattern_definitions=LINES),
        _entity("mpolygon", loop, color_index=color))
    assert [e.dxf.color for e in (solid, lined, mpolygon)] == [color] * 3


@pytest.mark.parametrize("kind", (0, 1, 2))
def test_a_pattern_is_drawn_with_the_lines_of_the_ir(kind):
    (hatch,), report = _drawn(_hatch(
        is_solid_fill=False, pattern_name="NET", pattern_type=kind, pattern_angle=math.pi / 6, pattern_scale=100.0,
        pattern_double=True, pattern_origin=[7.0, 8.0], pattern_definitions=LINES))
    assert [(round(line.angle, 9), tuple(line.base_point), tuple(line.offset), line.dash_length_items)
            for line in hatch.pattern.lines] == [
        (0, (3, 4), (0, 100), []), (90, (3, 4), (-100, 0), [5, -2])]
    dxf = hatch.dxf
    assert (dxf.pattern_name, dxf.pattern_type, round(dxf.pattern_angle, 9), dxf.pattern_scale, dxf.pattern_double) == (
        "NET", kind, 30, 100, 1)
    assert tuple(hatch.get_xdata("ACAD")[0].value)[:2] == (7, 8)
    assert not report.skipped


def test_a_pattern_without_lines_is_counted():
    (hatch,), report = _drawn(_hatch(is_solid_fill=False, pattern_name="ANSI37", hatch_style=2, color=4))
    assert len(hatch.pattern.lines) == 2 and (hatch.dxf.hatch_style, hatch.dxf.color) == (2, 4)
    assert report.skipped == {"hatch_pattern:lines_not_in_ir": 1}


@pytest.mark.parametrize("style", (0, 1, 2))
def test_the_style_for_islands_stays(style):
    hatches, _ = _drawn(_hatch(hatch_style=style), _hatch(hatch_style=style, is_solid_fill=False, pattern_definitions=LINES))
    assert [h.dxf.hatch_style for h in hatches] == [style] * 2


def test_a_spline_edge_is_drawn():
    (hatch,), report = _drawn(_hatch(**_edges(
        {"type": "spline", "degree": 3, "rational": True, "control": [[0, 0], [1, 3], [4, 3], [5, 0]],
         "knots": [0, 0, 0, 0, 1, 1, 1, 1], "weights": [1, 0.5, 2, 1]},
        {"type": "line", "start": [5, 0], "end": [0, 0]})))
    spline = hatch.paths[0].edges[0]
    assert [tuple(p) for p in spline.control_points] == [(0, 0), (1, 3), (4, 3), (5, 0)]
    assert (spline.knot_values, spline.weights) == ([0, 0, 0, 0, 1, 1, 1, 1], [1, 0.5, 2, 1])
    assert not report.skipped


@pytest.mark.parametrize("ccw, start, end", ((True, (10, 0), (0, 10)), (False, (10, 0), (0, -10))))
def test_an_arc_edge_turns_the_way_it_turned(ccw, start, end):
    arc = {"type": "arc", "center": [0, 0], "radius": 10, "start_angle": 0, "end_angle": math.pi / 2, "ccw": ccw}
    (hatch,), _ = _drawn(_hatch(**_edges(arc)))
    edge = hatch.paths[0].edges[0]
    assert edge.ccw == ccw and {tuple(round(v, 6) + 0.0 for v in p) for p in (edge.start_point, edge.end_point)} == {start, end}


@pytest.mark.parametrize("ccw", (True, False))
def test_an_ellipse_edge_ends_where_it_ended(ccw):
    (hatch,), _ = _drawn(_hatch(**_edges(
        {"type": "ellipse", "center": [0, 0], "major": [10, 0], "ratio": 0.5, "start_angle": 0,
         "end_angle": math.pi / 4, "ccw": ccw})))
    edge = hatch.paths[0].edges[0]
    ends = sorted((tuple(p) for p in (edge.start_point, edge.end_point)), reverse=True)
    root = math.sqrt(0.5)
    assert ends[0] == pytest.approx((10, 0)) and ends[1] == pytest.approx((10 * root, (5 if ccw else -5) * root))


@pytest.mark.parametrize("flags", (0, 16))
def test_a_loop_keeps_its_type(flags):
    line = {"type": "line", "start": [0, 0], "end": [5, 0]}
    (hatch,), _ = _drawn(_hatch(**_edges(line, loop_type=flags)))
    assert hatch.paths[0].path_type_flags == flags


def test_the_loops_of_an_mpolygon_keep_their_direction():
    loop = {"vertices": [{"point": [*p, 0], "bulge": 0} for p in SQUARE]}
    (mpolygon,), report = _drawn(_entity("mpolygon", {"pattern_name": "ANSI31", "loops": [loop]}))
    assert not mpolygon.paths[0].is_closed
    assert report.skipped == {"mpolygon:pattern_lines_not_in_ir": 1}


def test_a_hatch_stays_tied_to_its_boundary():
    circle = _entity("circle", {"center": [0, 0, 0], "radius": 10}, "2B")
    ring = _edges({"type": "arc", "center": [0, 0], "radius": 10, "start_angle": 0, "end_angle": math.tau, "ccw": True})
    (tied, alone, lost, circle), report = _drawn(
        _hatch("1A", is_associative=True, assoc_source_handles=[["2B"]], **ring),
        _hatch("1B", is_associative=True, **ring),
        _hatch("1C", is_associative=True, assoc_source_handles=[["99"]], **ring), circle)
    assert [h.dxf.associative for h in (tied, alone, lost)] == [1, 1, 0]
    assert tied.paths[0].source_boundary_objects == [circle.dxf.handle]
    assert circle.reactors.get() == [tied.dxf.handle]
    assert report.skipped == {"hatch:boundary_object_not_drawn": 1}


def test_a_gradient_keeps_its_shape_and_says_that_its_colors_are_unknown():
    (known, unknown), report = _drawn(
        _hatch(is_gradient=True, gradient_name="INVSPHERICAL", gradient_angle=math.pi / 6),
        _hatch(is_gradient=True, gradient_name="OWN"))
    assert (known.gradient.name, round(known.gradient.rotation, 9)) == ("INVSPHERICAL", 30)
    assert known.gradient.color1 == known.gradient.color2 == (0, 255, 0)
    assert unknown.gradient is None and unknown.dxf.solid_fill == 1
    assert report.skipped == {"hatch_gradient:colors_not_in_ir": 1, "hatch_gradient:shape_not_in_dxf": 1}
