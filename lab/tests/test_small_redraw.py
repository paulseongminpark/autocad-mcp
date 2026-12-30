from __future__ import annotations

import io
import math

import ezdxf
import pytest
from ezdxf.xclip import XClip

from build_from_ir import build_dxf_from_ir

IDENTITY = [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1]
STYLE = {"name": "WIDE", "font_file": "", "typeface": "Batang", "bold": True, "italic": True,
         "width_factor": 1.5, "oblique_angle": 0, "height": 0}


def _entity(kind, handle="1A", more=None, **geometry):
    return {"handle": handle, "class": "AcDbEntity", "space": "model", "layer": "0",
            "geometry": {**geometry, "kind": kind}, **(more or {})}


def _built(*entities, members=(), styles=(STYLE,), **ir):
    doc, report = build_dxf_from_ir({
        "symbol_tables": {"layers": [{"name": "0"}], "text_styles": [*styles]},
        "block_definitions": [{"name": "PART", "def_entities": [*members]}], "entities": [*entities], **ir})
    assert not report.errors
    return doc, report.skipped


def _drawn(*entities, **more):
    doc, skipped = _built(*entities, **more)
    stream = io.StringIO()
    doc.write(stream)
    stream.seek(0)
    return ezdxf.read(stream), skipped


def _wipeout(framed):
    return _entity("wipeout", origin=[0, 0, 0], u_vector=[9, 0, 0], v_vector=[0, 9, 0], image_size=[1, 1],
                   clip_boundary=[[0, 0], [1, 1]], frame_on=framed)


@pytest.mark.parametrize("framed, header, frame", (
    (True, None, 1), (True, 1, 1), (True, 2, 2), (True, 0, 1), (False, 0, 0), (False, 1, 0)))
def test_a_wipeout_keeps_its_frame(framed, header, frame):
    variables = {} if header is None else {"WIPEOUTFRAME": header}
    doc, _ = _drawn(_wipeout(framed), database={"header_vars": variables})
    assert doc.objects.get_wipeout_frame_setting() == (frame > 0)
    assert doc.rootdict["AcDbVariableDictionary"]["WIPEOUTFRAME"].dxf.value == str(frame)


def _definition(**geometry):
    return _entity("attribute", **{"tag": "NO", "text": "7", "position": [1, 2, 0], "height": 3,
                                   "is_default_alignment": True, **geometry})


@pytest.mark.parametrize("field, flag", (("invisible", 1), ("constant", 2), ("verifiable", 4), ("preset", 8)))
def test_an_attribute_definition_keeps_its_flags(field, flag):
    doc, skipped = _drawn(members=[_definition(), _definition(**{field: True})])
    assert [e.dxf.flags for e in doc.blocks.get("PART")] == [0, flag]
    assert not skipped


def test_an_aligned_attribute_definition_says_who_sets_its_position():
    doc, skipped = _drawn(members=[_definition(
        is_default_alignment=False, horizontal_mode=1, vertical_mode=0, alignment_point=[5, 2, 0])])
    assert tuple(doc.blocks.get("PART")[0].dxf.align_point) == (5, 2, 0)
    assert skipped == {"attribute:position_is_set_by_autocad": 1}


def test_a_hidden_entity_stays_hidden():
    doc, _ = _drawn(*(_entity("line", start=[0, 0, 0], end=[1, 0, 0], more={"visible": visible})
                      for visible in (True, False)))
    assert [e.dxf.invisible for e in doc.modelspace()] == [0, 1]


def _middle(box, **geometry):
    return _entity("text", more={"bbox": box}, **{
        "text": "HX", "position": [10, 20, 0], "height": 4, "horizontal_mode": 4, "vertical_mode": 0,
        "is_default_alignment": True, "style": "WIDE", **geometry})


def test_a_middle_text_is_held_at_the_middle_of_its_box():
    doc, skipped = _drawn(_middle([10, 20, 0, 18, 24, 0]), _middle([-18, 20, 0, -10, 24, 0], normal=[0, 0, -1]))
    assert [(e.dxf.halign, e.dxf.valign, tuple(e.dxf.align_point)) for e in doc.modelspace()] == [
        (4, 0, (14, 22, 0)), (4, 0, (14, 22, 0))]
    assert not skipped


def test_a_slanted_middle_text_is_measured_without_its_slant():
    slanted = {**STYLE, "oblique_angle": math.atan(0.5)}
    doc, skipped = _drawn(_middle([10, 20, 0, 20, 24, 0]), styles=[slanted])
    text = doc.modelspace()[0]
    assert text.dxf.align_point.isclose((14, 22, 0)) and text.dxf.oblique == pytest.approx(math.degrees(math.atan(0.5)))
    assert skipped == {"text:middle_point_measured_on_slanted_letters": 1}


@pytest.mark.parametrize("box", (None, [10, 20, 0, 10, 20, 0]))
def test_a_middle_text_without_a_box_is_counted(box):
    doc, skipped = _drawn(_middle(box))
    text = doc.modelspace()[0]
    assert (text.dxf.halign, tuple(text.dxf.insert)) == (0, (10, 20, 0))
    assert skipped == {"text:middle_point_not_in_ir": 1}


def test_words_take_the_width_and_the_typeface_of_their_style():
    text = _entity("text", text="HX", position=[0, 0, 0], height=4, style="WIDE", is_default_alignment=True)
    doc, _ = _drawn(text, members=[_definition(style="WIDE")])
    assert (doc.modelspace()[0].dxf.width, doc.blocks.get("PART")[0].dxf.width) == (1.5, 1.5)
    assert doc.styles.get("WIDE").get_extended_font_data() == ("Batang", True, True)


def _insert(clip=None, **semantics):
    more = {"xclip": {"enabled": True, "inverted": False, "elevation": 0, "front_clip": 1e300, "back_clip": 1e300,
                      "normal": [0, 0, 1], "boundary": [[0, 0], [50, 40]], "inv_block_xform": IDENTITY, **(clip or {})}}
    return _entity("block_reference", block_name="PART", position=[0, 0, 0], scale=[1, 1, 1],
                   instance_semantics=semantics, more=more if clip is not None else {})


def _clip(draw=_drawn, **clip):
    doc, skipped = draw(_insert(clip))
    path = XClip(doc.modelspace()[0])
    return path, path.get_spatial_filter(), skipped


def _rows(matrix):
    return [[round(value, 9) + 0.0 for value in matrix.get_col(row)] for row in range(3)]


def test_a_clip_is_drawn():
    moved = [2, 0, 0, -10, 0, 2, 0, -20, 0, 0, 2, 0, 0, 0, 0, 1]
    path, space, skipped = _clip(inv_block_xform=moved, boundary_wcs=[[0, 0, 0], [50, 40, 0]])
    assert [tuple(p) for p in space.boundary_vertices] == [(0, 0), (50, 40)]
    assert _rows(space.inverse_insert_matrix) == [moved[:4], moved[4:8], moved[8:12]]
    assert _rows(space.transform_matrix) == [IDENTITY[:4], IDENTITY[4:8], IDENTITY[8:12]]
    assert path.is_clipping_enabled and not path.is_inverted_clip and not skipped


def test_a_clip_that_is_off_stays_off():
    path, _, _ = _clip(enabled=False)
    assert path.has_clipping_path and not path.is_clipping_enabled


def test_a_clip_that_hides_the_inside_stays_so():
    path, space, _ = _clip(inverted=True)
    assert path.is_inverted_clip and len(space.boundary_vertices) == 2


def test_a_clip_on_another_plane_stays_on_it():
    half = math.sqrt(0.5)
    _, space, skipped = _clip(normal=[0, half, half], elevation=5, boundary_wcs=[
        [0, 5 * half, 5 * half], [-50, -35 * half, 45 * half]])
    assert _rows(space.transform_matrix) == [
        [-1, 0, 0, 0], [0, round(-half, 9), round(half, 9), 0], [0, round(half, 9), round(half, 9), -5]]
    assert tuple(space.dxf.extrusion) == (0, half, half) and not skipped


def test_a_clip_whose_normal_says_nothing_about_its_plane_stays_flat():
    _, space, skipped = _clip(normal=[0, -646, 37039], boundary_wcs=[[0, 0, 0], [50, 40, 0]])
    assert _rows(space.transform_matrix) == [IDENTITY[:4], IDENTITY[4:8], IDENTITY[8:12]]
    assert tuple(space.dxf.extrusion) == (0, -646, 37039) and not skipped


def test_the_planes_of_a_clip_are_drawn_and_counted():
    _, space, skipped = _clip(_built, front_clip=10, back_clip=-10)
    assert (space.dxf.front_clipping_plane_distance, space.dxf.back_clipping_plane_distance) == (10, -10)
    assert skipped == {"xclip:front_plane_is_dropped_by_autocad": 1, "xclip:back_plane_is_dropped_by_autocad": 1}


@pytest.mark.parametrize("clip, reason", (
    ({"boundary": []}, "boundary_not_in_ir"), ({"inv_block_xform": None}, "boundary_not_in_ir"),
    ({"boundary_wcs": [[1, 0, 0], [51, 40, 0]]}, "clip_space_not_in_ir")))
def test_a_clip_that_cannot_be_placed_is_counted(clip, reason):
    path, _, skipped = _clip(**clip)
    assert not path.has_clipping_path and skipped == {"xclip:" + reason: 1}


def test_an_array_of_blocks_stays_an_array():
    doc, skipped = _drawn(_insert(mode="MINSERT", row_count=2, column_count=3, row_spacing=50.0, column_spacing=70.0))
    dxf = doc.modelspace()[0].dxf
    assert (dxf.row_count, dxf.column_count, dxf.row_spacing, dxf.column_spacing) == (2, 3, 50, 70)
    assert not skipped


@pytest.mark.parametrize("mode, reason", (
    ("DYNAMIC", "dynamic_block_drawn_as_it_looks_now"), ("ANNOTATIVE", "annotative_scales_not_rebuilt"),
    ("MINSERT", "array_of_one_drawn_as_a_single_block"), ("STATIC_SINGLE", None)))
def test_a_block_that_loses_its_kind_is_counted(mode, reason):
    _, skipped = _drawn(_insert(mode=mode, row_count=1, column_count=1, row_spacing=0.0, column_spacing=0.0))
    assert skipped == ({"block_reference:" + reason: 1} if reason else {})
