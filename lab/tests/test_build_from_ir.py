#!/usr/bin/env python3
from __future__ import annotations

import io
import math
import os
import tempfile
import unittest


import ezdxf

from build_from_ir import (
    SUPPORTED_KINDS, BuildReport, build_dxf_from_ir,
)
from ir_builder import make_fixture_ir


def _reload(doc):
    stream = io.StringIO()
    doc.write(stream)
    stream.seek(0)
    return ezdxf.read(stream)


def _ir(entities=None, *, symbol_tables=None, block_definitions=None):
    tables = {"layers": [{"name": "0"}]}
    if symbol_tables:
        tables.update(symbol_tables)
    return {
        "schema": "autocad_mcp.dwg_graph_ir.v1",
        "ir_version": "test",
        "coverage_level": "native_full",
        "source": {"dwg_name": "synthetic.dwg"},
        "database": {"header_vars": {}},
        "symbol_tables": tables,
        "block_definitions": block_definitions or [],
        "block_references": [],
        "entities": entities or [],
        "diagnostics": {"entity_count": len(entities or [])},
    }


def _ent(kind, geometry, *, handle="1A", layer="0", space="model", **top_level):
    ent = {
        "handle": handle,
        "class": "AcDbEntity",
        "dxf_name": kind.upper(),
        "owner_handle": "1F",
        "space": space,
        "layer": layer,
        "bbox": None,
        "geometry": dict(geometry, kind=kind),
        "source": {"extractor": "test", "engine_tier": "test", "route": "test",
                   "decoded": True},
    }
    ent.update(top_level)
    return ent


class PublicApiTest(unittest.TestCase):
    def test_returns_drawing_and_report(self):
        doc, report = build_dxf_from_ir(make_fixture_ir())
        self.assertIsInstance(report, BuildReport)
        self.assertEqual(report.added["line"], 1)
        self.assertEqual(report.added["circle"], 1)
        self.assertEqual(report.added["block_reference"], 1)
        self.assertEqual(report.total_added, 3)
        self.assertEqual(dict(report.errors), {})
        self.assertIn("0", doc.layers)

    def test_out_path_writes_a_readable_dxf(self):
        with tempfile.TemporaryDirectory() as tmp:
            out = os.path.join(tmp, "sub", "rebuilt.dxf")
            _, report = build_dxf_from_ir(make_fixture_ir(), out)
            self.assertTrue(os.path.isfile(out))
            again = ezdxf.readfile(out)
            self.assertEqual(len(list(again.modelspace())), report.total_added)

    def test_roundtrip_kind_counts_match_the_ir(self):
        ir = make_fixture_ir()
        doc, report = build_dxf_from_ir(ir)
        want = {}
        for ent in ir["entities"]:
            want[ent["dxf_name"]] = want.get(ent["dxf_name"], 0) + 1
        got = {}
        for entity in _reload(doc).modelspace():
            got[entity.dxftype()] = got.get(entity.dxftype(), 0) + 1
        self.assertEqual(got, want)
        self.assertEqual(report.total_skipped, 0)

    def test_unrebuildable_kind_is_counted_with_a_reason(self):
        _, report = build_dxf_from_ir(_ir([_ent("region", {})]))
        self.assertEqual(report.total_added, 0)
        self.assertEqual(report.skipped["region:acis_binary_not_in_ir"], 1)

    def test_supported_kinds_cover_the_defect_issues(self):
        for kind in ("wipeout", "spline", "hatch", "face3d", "leader",
                     "lwpolyline", "dimension"):
            self.assertIn(kind, SUPPORTED_KINDS)

    def test_unknown_kind_is_counted_not_dropped(self):
        _, report = build_dxf_from_ir(_ir([_ent("some_future_kind", {})]))
        self.assertEqual(report.skipped["some_future_kind:unrecognized_kind"], 1)

    def test_symbol_tables_are_rebuilt(self):
        ir = _ir(symbol_tables={
            "layers": [{"name": "0"}, {"name": "WALLS", "color_index": 3,
                                       "linetype": "DASHED", "lineweight": 25}],
            "linetypes": [{"name": "DASHED", "pattern_length": 0.6,
                           "dash_lengths": [0.4, -0.2], "description": "dashed"}],
            "text_styles": [{"name": "NOTES", "font_file": "romans.shx",
                             "width_factor": 0.8}],
        })
        doc, report = build_dxf_from_ir(ir)
        reloaded = _reload(doc)
        self.assertIn("WALLS", reloaded.layers)
        self.assertEqual(reloaded.layers.get("WALLS").dxf.color, 3)
        self.assertEqual(reloaded.layers.get("WALLS").dxf.linetype, "DASHED")
        self.assertIn("DASHED", reloaded.linetypes)
        self.assertEqual(reloaded.styles.get("NOTES").dxf.font, "romans.shx")
        self.assertEqual(report.added["table:layer"], 2)


class Issue81XrefTest(unittest.TestCase):
    PATH = "..\\units\\plan.dwg"

    def _build(self, *entities, status="resolved"):
        insert = _ent("block_reference", {"block_name": "plan", "position": [10.0, 5.0, 0.0]})
        under = _ent("block_reference", {"block_name": "grid", "position": [0.0, 0.0, 0.0]}, handle="1B")
        ir = _ir([insert, under, *entities], symbol_tables={
            "layers": [{"name": "0"}, {"name": "plan|WALL", "color_index": 3, "linetype": "plan|DASHED"},
                       {"name": "deep|LINES"}],
            "linetypes": [{"name": "plan|DASHED", "pattern_length": 0.6, "dash_lengths": [0.4, -0.2]}],
            "text_styles": [{"name": "Standard"}, {"name": "plan|NOTES", "font_file": "romans.shx"}],
            "dim_styles": [{"name": "Standard"}, {"name": "plan|DIM"}]},
            block_definitions=[{"name": "plan|DOOR", "def_entities": [
                _ent("line", {"start": [0, 0, 0], "end": [1, 0, 0]}, space="block")]}])
        ir["xrefs"] = [{"name": "plan", "path": self.PATH, "is_overlay": False, "status": status},
                       {"name": "grid", "path": "grid.dwg", "is_overlay": True, "status": "not_found"},
                       {"name": "deep", "path": "deep.dwg", "is_overlay": False, "status": "resolved"}]
        doc, report = build_dxf_from_ir(ir)
        return _reload(doc), report

    def test_an_insert_of_an_xref_stays_an_insert_of_that_file(self):
        doc, report = self._build()
        self.assertEqual([(e.dxf.name, tuple(e.dxf.insert)) for e in doc.modelspace()],
                         [("plan", (10.0, 5.0, 0.0)), ("grid", (0.0, 0.0, 0.0))])
        plan, grid = (doc.blocks.get(name).block.dxf for name in ("plan", "grid"))
        self.assertEqual((plan.xref_path, plan.flags & 12), (self.PATH, 4))
        self.assertEqual((grid.xref_path, grid.flags & 12), ("grid.dwg", 12))
        self.assertEqual(dict(report.errors), {})

    def test_every_name_with_a_bar_says_that_it_belongs_to_an_xref(self):
        doc, _ = self._build()
        named = [e for table in (doc.layers, doc.linetypes, doc.styles, doc.dimstyles)
                 for e in table if "|" in e.dxf.name]
        self.assertEqual({e.dxf.name for e in named}, {"plan|WALL", "deep|LINES", "plan|DASHED"})
        self.assertEqual([e.dxf.name for e in named if not e.dxf.flags & 16], [])
        self.assertEqual(doc.layers.get("plan|WALL").dxf.linetype, "plan|DASHED")

    def test_what_the_xref_brings_itself_is_counted_and_left_out(self):
        doc, report = self._build(status="unloaded")
        self.assertNotIn("plan|DOOR", doc.blocks)
        self.assertNotIn("deep", doc.blocks)
        self.assertEqual(dict(report.skipped), {
            "text_styles:comes_with_the_xref": 1, "dim_styles:comes_with_the_xref": 1,
            "block_definitions:comes_with_the_xref": 1,
            "xref:not_inserted_in_this_drawing": 1, "xref:unloaded_state_not_kept": 1})


class Issue60DefpointsCasingTest(unittest.TestCase):
    def _uppercase_defpoints_ir(self):
        return _ir(
            [_ent("point", {"position": [1.0, 2.0, 0.0]}, layer="DEFPOINTS")],
            symbol_tables={"layers": [{"name": "0"},
                                      {"name": "DEFPOINTS", "color_index": 3}]},
        )

    def test_layer_table_keeps_the_original_casing(self):
        doc, report = build_dxf_from_ir(self._uppercase_defpoints_ir())
        reloaded = _reload(doc)
        names = [layer.dxf.name for layer in reloaded.layers]
        self.assertIn("DEFPOINTS", names)
        self.assertNotIn("Defpoints", names)
        self.assertEqual(reloaded.layers.get("DEFPOINTS").dxf.color, 3)
        self.assertEqual(report.added["table:layer_recased"], 1)

    def test_entity_lands_on_the_original_layer_name(self):
        doc, _ = build_dxf_from_ir(self._uppercase_defpoints_ir())
        points = list(_reload(doc).modelspace().query("POINT"))
        self.assertEqual(len(points), 1)
        self.assertEqual(points[0].dxf.layer, "DEFPOINTS")


class Issue73OneRuleForNamesTest(unittest.TestCase):
    DRESSED = {"layers": [{"name": "0"}, {"name": "DEFPOINTS"}, {"name": "Walls", "linetype": "CONTINUOUS"}],
               "linetypes": [{"name": "BYLAYER"}, {"name": "BYBLOCK"}, {"name": "CONTINUOUS"}],
               "text_styles": [{"name": "STANDARD", "font_file": "txt"}, {"name": "Notes", "font_file": "romans.shx"},
                               {"name": "STANDARD", "font_file": "ltypeshp.shx", "is_shape_file": True}],
               "dim_styles": [{"name": "STANDARD"}, {"name": "Tenth"}],
               "app_ids": [{"name": "ACAD"}, {"name": "Marks"}],
               "ucs": [{"name": "Site"}]}

    def _tables(self, doc):
        return {"layers": doc.layers, "linetypes": doc.linetypes, "text_styles": doc.styles,
                "dim_styles": doc.dimstyles, "app_ids": doc.appids}

    def test_every_table_keeps_the_names_of_the_drawing(self):
        doc, report = build_dxf_from_ir(_ir(symbol_tables=self.DRESSED))
        reloaded = _reload(doc)
        for key, table in self._tables(reloaded).items():
            names = {r["name"] for r in self.DRESSED[key] if not r.get("is_shape_file")}
            self.assertLessEqual(names, {e.dxf.name for e in table}, key)
        self.assertEqual(reloaded.styles.get("STANDARD").dxf.font, "txt")
        self.assertIsNotNone(reloaded.styles.find_shx("ltypeshp.shx"))
        self.assertEqual(report.skipped["table:ucs:not_rebuilt"], 1)
        self.assertEqual(dict(report.errors), {})

    def test_a_second_record_of_one_name_is_counted_in_every_table(self):
        twice = {key: [{"name": "Same"}, {"name": "SAME"}] for key in self._tables(ezdxf.new())}
        _, report = build_dxf_from_ir(_ir(symbol_tables=twice))
        self.assertEqual(dict(report.skipped), {
            f"{kind}:SAME:same_name_as:Same": 1
            for kind in ("layer", "linetype", "text_style", "dim_style", "app_id")})

    def test_a_block_used_before_its_definition_keeps_its_contents(self):
        def line(handle):
            return _ent("line", {"start": [0, 0, 0], "end": [1, 0, 0]}, space="block", handle=handle)
        use = _ent("block_reference", {"block_name": "LATER", "position": [0, 0, 0]}, space="block")
        doc, report = build_dxf_from_ir(_ir(block_definitions=[
            {"name": "First", "def_entities": [use]},
            {"name": "Later", "def_entities": [line("2A"), line("2B")]}]))
        self.assertEqual(len(doc.blocks.get("Later")), 2)
        self.assertEqual(dict(report.skipped), {})

    def test_texts_and_dimensions_keep_their_own_style(self):
        at = {"position": [0, 0, 0], "text": "a", "style": "NOTES"}
        doc, _ = build_dxf_from_ir(_ir([
            _ent("text", at), _ent("mtext", at, handle="1B"),
            _ent("dimension", {"xline1_point": [0, 0, 0], "xline2_point": [5, 0, 0],
                               "dim_line_point": [0, 3, 0], "style": "Tenth"}, handle="1C")],
            symbol_tables=self.DRESSED))
        text, mtext, dimension = _reload(doc).modelspace()
        self.assertEqual((text.dxf.style, mtext.dxf.style, dimension.dxf.dimstyle),
                         ("Notes", "Notes", "Tenth"))


class Issue54DimstylePruneTest(unittest.TestCase):
    def _uppercase_standard_ir(self):
        return _ir(
            [_ent("dimension", {"xline1_point": [0.0, 0.0, 0.0],
                                "xline2_point": [10.0, 0.0, 0.0],
                                "dim_line_point": [5.0, 5.0, 0.0],
                                "measurement": 10.0, "rotation": 0.0},
                  layer="DIMS")],
            symbol_tables={"dim_styles": [{"name": "STANDARD",
                                           "dim_vars": {"DIMTXT": 3.75}}]},
        )

    def test_referenced_uppercase_standard_survives(self):
        doc, report = build_dxf_from_ir(self._uppercase_standard_ir())
        reloaded = _reload(doc)
        self.assertIn("STANDARD", reloaded.dimstyles)
        self.assertEqual(reloaded.dimstyles.get("STANDARD").dxf.dimtxt, 3.75)
        self.assertEqual(report.added["table:prune_dimstyle_std"], 0)

    def test_dimension_reference_resolves_after_reload(self):
        doc, _ = build_dxf_from_ir(self._uppercase_standard_ir())
        reloaded = _reload(doc)
        dims = list(reloaded.modelspace().query("DIMENSION"))
        self.assertEqual(len(dims), 1)
        self.assertIn(dims[0].dxf.dimstyle, reloaded.dimstyles)


class Issue88DimensionAnchorTest(unittest.TestCase):
    CHORD = [600 - 600 / math.sqrt(2), 600 - 600 / math.sqrt(2), 0.0]
    A, B, C, D, E = ([1.0, 2.0, 0.0], [11.0, 2.0, 0.0], [5.0, 9.0, 0.0],
                     [1.0, 12.0, 0.0], [8.0, 8.0, 0.0])
    LINEAR = {"xline1_point": A, "xline2_point": B, "dim_line_point": C}
    ARC = {"center": A, "xline1_point": B, "xline2_point": D, "arc_point": E}
    KINDS = {
        "AcDbRotatedDimension": ({**LINEAR, "rotation": 0.5}, {}, "DIMENSION", 0,
                                 {"defpoint": C, "defpoint2": A, "defpoint3": B}),
        "AcDbAlignedDimension": (LINEAR, {}, "DIMENSION", 1,
                                 {"defpoint": C, "defpoint2": A, "defpoint3": B}),
        "AcDb2LineAngularDimension": (
            {"xline1_start": A, "xline1_end": B, "xline2_start": C, "xline2_end": D,
             "arc_point": E}, {}, "DIMENSION", 2,
            {"defpoint": D, "defpoint2": A, "defpoint3": B, "defpoint4": C, "defpoint5": E}),
        "AcDbDiametricDimension": ({"chord_point": A, "far_chord_point": B},
                                   {"leader_length": 3.0}, "DIMENSION", 3,
                                   {"defpoint": B, "defpoint4": A}),
        "AcDbRadialDimension": ({"center": [600.0, 600.0, 0.0], "chord_point": CHORD},
                                {"leader_length": 3.0}, "DIMENSION", 4,
                                {"defpoint": [600.0, 600.0, 0.0], "defpoint4": CHORD}),
        "AcDb3PointAngularDimension": (ARC, {}, "DIMENSION", 5, {
            "defpoint": E, "defpoint2": B, "defpoint3": D, "defpoint4": A}),
        "AcDbArcDimension": (ARC, {}, "ARC_DIMENSION", 5, {
            "defpoint": E, "defpoint2": B, "defpoint3": D, "defpoint4": A}),
        "AcDbOrdinateDimension": ({"defining_point": A, "leader_end_point": B,
                                   "use_x_axis": True}, {"origin": C}, "DIMENSION", 6 | 64,
                                  {"defpoint": C, "defpoint2": A, "defpoint3": B}),
    }

    def _rebuilt(self, cls):
        geometry, top_level, *_ = self.KINDS[cls]
        doc, report = build_dxf_from_ir(_ir(
            [_ent("dimension", {**geometry, "position": self.E, "text": "<> TYP",
                                "style": "SECOND"}, **{"class": cls}, **top_level)],
            symbol_tables={"dim_styles": [{"name": "FIRST"}, {"name": "SECOND"}]}))
        self.assertEqual(report.total_skipped + report.total_errors, 0, (cls, report.to_dict()))
        return list(_reload(doc).modelspace())[0]

    def test_every_kind_keeps_its_points(self):
        for cls, (_, _, dxftype, dimtype, points) in self.KINDS.items():
            dimension = self._rebuilt(cls)
            self.assertEqual((dimension.dxftype(), dimension.dxf.dimtype & ~32),
                             (dxftype, dimtype), cls)
            for name, point in {**points, "text_midpoint": self.E}.items():
                self.assertTrue(dimension.dxf.get(name).isclose(point), (cls, name))

    def test_every_kind_keeps_its_text_and_style(self):
        for cls in self.KINDS:
            dimension = self._rebuilt(cls)
            self.assertEqual((dimension.dxf.text, dimension.dxf.dimstyle),
                             ("<> TYP", "SECOND"), cls)

    def test_angle_and_leader_length_survive(self):
        self.assertAlmostEqual(self._rebuilt("AcDbRotatedDimension").dxf.angle, math.degrees(0.5))
        self.assertEqual(self._rebuilt("AcDbRadialDimension").dxf.leader_length, 3.0)


class Issue58ShapeFileStyleTest(unittest.TestCase):
    def _shape_record_ir(self):
        return _ir(symbol_tables={"text_styles": [
            {"name": "Standard", "font_file": "arial.ttf", "is_shape_file": False},
            {"name": "STANDARD", "font_file": "SYMBOL", "is_shape_file": True},
            {"name": "", "font_file": "ltypeshp.shx", "is_shape_file": True},
        ]})

    def test_text_style_font_is_not_corrupted_by_a_shape_record(self):
        doc, _ = build_dxf_from_ir(self._shape_record_ir())
        self.assertEqual(_reload(doc).styles.get("Standard").dxf.font, "arial.ttf")

    def test_shape_records_are_restored_as_shx_entries(self):
        doc, report = build_dxf_from_ir(self._shape_record_ir())
        reloaded = _reload(doc)
        self.assertIsNotNone(reloaded.styles.find_shx("SYMBOL"))
        self.assertIsNotNone(reloaded.styles.find_shx("ltypeshp.shx"))
        self.assertEqual(report.added["table:shape_file"], 2)


class Issue51BlockDimensionInlineTest(unittest.TestCase):
    def _ir_with_block_dimension(self):
        dim = _ent("dimension", {"xline1_point": [0.0, 0.0, 0.0],
                                 "xline2_point": [10.0, 0.0, 0.0],
                                 "dim_line_point": [5.0, 5.0, 0.0],
                                 "measurement": 10.0, "rotation": 0.0},
                   handle="D1", layer="DIMS", space="block",
                   dim_block_name="*D1")
        return _ir(
            [_ent("block_reference", {"position": [0.0, 0.0, 0.0],
                                      "block_name": "FRAME"}, handle="I1")],
            symbol_tables={"layers": [{"name": "0"}, {"name": "DIMS"}]},
            block_definitions=[
                {"name": "*D1", "def_entities": [
                    _ent("line", {"start": [0.0, 5.0, 0.0], "end": [10.0, 5.0, 0.0]},
                         handle="L1", layer="DIMS", space="block"),
                    _ent("line", {"start": [0.0, 0.0, 0.0], "end": [0.0, 5.0, 0.0]},
                         handle="L2", layer="DIMS", space="block"),
                ]},
                {"name": "FRAME", "def_entities": [dim]},
            ],
        )

    def test_default_keeps_the_dimension_and_its_anonymous_block(self):
        doc, report = build_dxf_from_ir(self._ir_with_block_dimension())
        reloaded = _reload(doc)
        self.assertIn("*D1", reloaded.blocks)
        frame = reloaded.blocks.get("FRAME")
        self.assertEqual([e.dxftype() for e in frame], ["DIMENSION"])
        self.assertEqual(frame[0].dxf.geometry, "*D1")
        self.assertEqual(report.added["dim_inlined"], 0)
        self.assertEqual(len(list(reloaded.modelspace().query("INSERT"))), 1)

    def test_inline_option_expands_the_anonymous_block_contents(self):
        doc, report = build_dxf_from_ir(self._ir_with_block_dimension(),
                                        inline_block_dims=True)
        reloaded = _reload(doc)
        frame = reloaded.blocks.get("FRAME")
        self.assertEqual([e.dxftype() for e in frame], ["LINE", "LINE"])
        self.assertEqual(report.added["dim_inlined"], 1)
        self.assertIn("*D1", reloaded.blocks)


class Issue87DimensionBlocksOfOtherScalesTest(unittest.TestCase):
    def _ir_with_two_pictures_of_one_dimension(self):
        picture = [_ent("line", {"start": [0.0, 5.0, 0.0], "end": [10.0, 5.0, 0.0]},
                        space="block")]
        return _ir(
            [_ent("dimension", {"xline1_point": [0.0, 0.0, 0.0],
                                "xline2_point": [10.0, 0.0, 0.0],
                                "dim_line_point": [5.0, 5.0, 0.0], "rotation": 0.0},
                  dim_block_name="*D1"),
             _ent("block_reference", {"position": [0.0, 0.0, 0.0], "block_name": "*U3"})],
            block_definitions=[
                {"name": name, "anonymous": name[0] == "*", "def_entities": picture}
                for name in ("*D1", "*D2", "*U3", "*T4", "SPARE")])

    def test_only_the_dimension_picture_that_is_not_drawn_is_left_out_with_a_reason(self):
        doc, report = build_dxf_from_ir(self._ir_with_two_pictures_of_one_dimension())
        blocks = _reload(doc).blocks
        self.assertEqual([name in blocks for name in ("*D1", "*D2", "*U3", "*T4", "SPARE")],
                         [True, False, True, True, True])
        self.assertEqual(report.skipped["block:dimension_picture_not_drawn"], 1)

    def test_a_dimension_picture_that_an_insert_draws_keeps_its_contents(self):
        ir = self._ir_with_two_pictures_of_one_dimension()
        ir["entities"].append(_ent("block_reference", {"position": [0.0, 0.0, 0.0], "block_name": "*D2"}))
        doc, report = build_dxf_from_ir(ir)
        self.assertEqual([e.dxftype() for e in _reload(doc).blocks.get("*D2")], ["LINE"])
        self.assertEqual(report.skipped["block:dimension_picture_not_drawn"], 0)

    def test_anonymous_blocks_are_marked_as_anonymous(self):
        doc, _ = build_dxf_from_ir(self._ir_with_two_pictures_of_one_dimension())
        blocks = _reload(doc).blocks
        self.assertEqual([blocks.get(name).block.dxf.flags for name in ("*D1", "*U3", "*T4", "SPARE")],
                         [1, 1, 1, 0])


class Issue49WipeoutLayerTest(unittest.TestCase):
    def _wipeout_ir(self):
        return _ir(
            [_ent("wipeout", {"origin": [10.0, 20.0, 0.0],
                              "u_vector": [30.0, 0.0, 0.0],
                              "v_vector": [0.0, 15.0, 0.0],
                              "image_size": [1.0, 1.0],
                              "clip_boundary_type": 2,
                              "clip_boundary": [[-0.5, 0.5], [0.5, 0.5],
                                                [0.5, -0.5], [-0.5, -0.5]],
                              "frame_on": True}, layer="PV-MASK")],
            symbol_tables={"layers": [{"name": "0"}, {"name": "PV-MASK"}]},
        )

    def test_wipeout_keeps_its_original_layer(self):
        doc, report = build_dxf_from_ir(self._wipeout_ir())
        wipeouts = list(_reload(doc).modelspace().query("WIPEOUT"))
        self.assertEqual(len(wipeouts), 1)
        self.assertEqual(wipeouts[0].dxf.layer, "PV-MASK")
        self.assertEqual(report.added["wipeout"], 1)

    def test_masking_area_returns_to_the_original_wcs_rectangle(self):
        doc, _ = build_dxf_from_ir(self._wipeout_ir())
        wipeout = list(_reload(doc).modelspace().query("WIPEOUT"))[0]
        corners = {(round(p.x, 6), round(p.y, 6)) for p in wipeout.boundary_path_wcs()}
        self.assertEqual(corners, {(10.0, 20.0), (40.0, 20.0),
                                   (40.0, 35.0), (10.0, 35.0)})


class Issue53PeriodicSplineTest(unittest.TestCase):
    @staticmethod
    def _ring(count=8, radius=10.0):
        import math as _math
        return [[radius * _math.cos(i * 2 * _math.pi / count),
                 radius * _math.sin(i * 2 * _math.pi / count), 0.0]
                for i in range(count)]

    def _periodic_ir(self):
        control = self._ring()
        return _ir([_ent("spline", {"degree": 3, "closed": True},
                         layer="0",
                         spline_control_points=control,
                         spline_knots=[float(i) for i in range(len(control) + 1)])])

    def test_periodic_spline_gets_a_valid_dxf_knot_vector(self):
        doc, report = build_dxf_from_ir(self._periodic_ir())
        splines = list(_reload(doc).modelspace().query("SPLINE"))
        self.assertEqual(len(splines), 1)
        spline = splines[0]
        self.assertGreater(len(spline.knots), 0)
        self.assertEqual(len(spline.knots),
                         len(spline.control_points) + spline.dxf.degree + 1)
        self.assertEqual(report.added["spline_periodic"], 1)
        self.assertEqual(report.total_added, 1)

    def test_standard_knot_vector_is_passed_through_unchanged(self):
        control = [[0.0, 0.0, 0.0], [1.0, 2.0, 0.0], [3.0, 2.0, 0.0], [4.0, 0.0, 0.0]]
        knots = [0.0, 0.0, 0.0, 0.0, 1.0, 1.0, 1.0, 1.0]
        doc, report = build_dxf_from_ir(_ir([
            _ent("spline", {"degree": 3, "closed": False},
                 spline_control_points=control, spline_knots=knots)]))
        spline = list(_reload(doc).modelspace().query("SPLINE"))[0]
        self.assertEqual(list(spline.knots), knots)
        self.assertEqual(report.added["spline_periodic"], 0)

    def test_mismatched_knot_count_is_synthesized_never_left_empty(self):
        control = [[0.0, 0.0, 0.0], [1.0, 2.0, 0.0], [3.0, 2.0, 0.0], [4.0, 0.0, 0.0]]
        doc, report = build_dxf_from_ir(_ir([
            _ent("spline", {"degree": 3, "closed": False},
                 spline_control_points=control, spline_knots=[0.0, 1.0, 2.0])]))
        spline = list(_reload(doc).modelspace().query("SPLINE"))[0]
        self.assertEqual(len(spline.knots),
                         len(spline.control_points) + spline.dxf.degree + 1)
        self.assertEqual(report.added["spline_knots_synthesized"], 1)


class Issue56Face3dTest(unittest.TestCase):
    def _face_ir(self):
        return _ir([_ent("face3d", {"p0": [0.0, 0.0, 30.0], "p1": [10.0, 0.0, 30.0],
                                    "p2": [10.0, 10.0, -0.0002],
                                    "p3": [0.0, 10.0, -0.0002],
                                    "edge_visibility": [True, False, True, False]},
                         layer="ROOF")],
                   symbol_tables={"layers": [{"name": "0"}, {"name": "ROOF"}]})

    def test_face3d_is_created_with_z_preserved(self):
        doc, report = build_dxf_from_ir(self._face_ir())
        faces = list(_reload(doc).modelspace().query("3DFACE"))
        self.assertEqual(len(faces), 1)
        self.assertEqual(report.added["face3d"], 1)
        self.assertAlmostEqual(faces[0].dxf.vtx0.z, 30.0)
        self.assertAlmostEqual(faces[0].dxf.vtx2.z, -0.0002)
        self.assertEqual(faces[0].dxf.layer, "ROOF")

    def test_edge_visibility_bits_survive_the_roundtrip(self):
        doc, _ = build_dxf_from_ir(self._face_ir())
        face = list(_reload(doc).modelspace().query("3DFACE"))[0]
        self.assertEqual(face.dxf.invisible_edges, 2 | 8)
        self.assertEqual(face.dxf.invisible, 0)


class Issue59LeaderAndElevationTest(unittest.TestCase):
    def test_leader_stays_a_leader(self):
        doc, report = build_dxf_from_ir(_ir([
            _ent("leader", {"vertices": [[0.0, 0.0, 0.0], [5.0, 5.0, 0.0],
                                         [10.0, 5.0, 0.0]],
                            "has_arrow_head": True, "splined": False},
                 layer="0")]))
        modelspace = _reload(doc).modelspace()
        self.assertEqual(len(list(modelspace.query("LEADER"))), 1)
        self.assertEqual(len(list(modelspace.query("POLYLINE"))), 0)
        leader = list(modelspace.query("LEADER"))[0]
        self.assertEqual(leader.dxf.has_arrowhead, 1)
        self.assertEqual(leader.dxf.path_type, 0)
        self.assertEqual(report.added["leader"], 1)

    def test_splined_leader_keeps_its_spline_path_type(self):
        doc, _ = build_dxf_from_ir(_ir([
            _ent("leader", {"vertices": [[0.0, 0.0, 0.0], [5.0, 5.0, 0.0],
                                         [10.0, 5.0, 0.0]],
                            "has_arrow_head": False, "splined": True})]))
        leader = list(_reload(doc).modelspace().query("LEADER"))[0]
        self.assertEqual(leader.dxf.path_type, 1)
        self.assertEqual(leader.dxf.has_arrowhead, 0)

    def test_lwpolyline_elevation_is_recovered_from_vertex_z(self):
        z = 2000000.020962
        doc, _ = build_dxf_from_ir(_ir([
            _ent("lwpolyline", {"vertices": [{"point": [0.0, 0.0, z]},
                                             {"point": [10.0, 0.0, z]},
                                             {"point": [10.0, 5.0, z]}],
                                "closed": True})]))
        lwpolyline = list(_reload(doc).modelspace().query("LWPOLYLINE"))[0]
        self.assertAlmostEqual(lwpolyline.dxf.elevation, z, places=6)

    def test_explicit_lwpolyline_elevation_is_used_as_is(self):
        doc, _ = build_dxf_from_ir(_ir([
            _ent("lwpolyline", {"elevation": -0.023448,
                                "vertices": [{"point": [0.0, 0.0, 0.0]},
                                             {"point": [10.0, 0.0, 0.0]}],
                                "closed": False})]))
        lwpolyline = list(_reload(doc).modelspace().query("LWPOLYLINE"))[0]
        self.assertAlmostEqual(lwpolyline.dxf.elevation, -0.023448)


class Issue84Polyline2dTest(unittest.TestCase):
    VERTICES = [
        {"point": [0.0, 0.0, 50.0], "bulge": 0.5, "start_width": 1.0, "end_width": 2.0},
        {"point": [100.0, 0.0, 50.0], "bulge": -0.3, "start_width": 3.0, "end_width": 4.0},
        {"point": [100.0, 80.0, 50.0], "bulge": 0.0, "start_width": 0.0, "end_width": 0.0},
    ]

    def test_raised_2d_polyline_keeps_its_kind_bulges_widths_and_height(self):
        doc, _ = build_dxf_from_ir(_ir([
            _ent("polyline", {"vertices": self.VERTICES, "closed": True, "elevation": 50.0,
                              "normal": [0.0, 0.0, 1.0], "default_start_width": 0.75},
                 **{"class": "AcDb2dPolyline"})]))
        polyline = list(_reload(doc).modelspace().query("POLYLINE"))[0]
        self.assertTrue(polyline.is_2d_polyline)
        self.assertTrue(polyline.is_closed)
        self.assertEqual(polyline.dxf.elevation.z, 50.0)
        self.assertFalse(polyline.dxf.hasattr("default_start_width"))
        self.assertEqual(
            [{"point": list(v.dxf.location), "bulge": v.dxf.bulge,
              "start_width": v.dxf.start_width, "end_width": v.dxf.end_width}
             for v in polyline.vertices], self.VERTICES)

    def test_flat_3d_polyline_stays_3d(self):
        doc, _ = build_dxf_from_ir(_ir([
            _ent("polyline", {"vertices": [{"point": [0.0, 0.0, 0.0]},
                                           {"point": [10.0, 0.0, 0.0]}], "closed": False},
                 **{"class": "AcDb3dPolyline"})]))
        self.assertTrue(list(_reload(doc).modelspace().query("POLYLINE"))[0].is_3d_polyline)

    def test_lwpolyline_keeps_the_width_of_each_vertex(self):
        doc, _ = build_dxf_from_ir(_ir([
            _ent("lwpolyline", {"vertices": self.VERTICES, "closed": False})]))
        lwpolyline = list(_reload(doc).modelspace().query("LWPOLYLINE"))[0]
        self.assertEqual([tuple(p) for p in lwpolyline.get_points("seb")],
                         [(1.0, 2.0, 0.5), (3.0, 4.0, -0.3), (0.0, 0.0, 0.0)])


class Issue84SmoothedPolylineTest(unittest.TestCase):
    def _rebuilt(self, legacy_type, *vertex_types):
        vertices = [{"point": [float(i), 0.0, 0.0], **({"vertex_type": t} if t else {})}
                    for i, t in enumerate(vertex_types)]
        doc, _ = build_dxf_from_ir(_ir([
            _ent("polyline", {"vertices": vertices, "closed": False,
                              "legacy_polyline_type": legacy_type},
                 **{"class": "AcDb2dPolyline"})]))
        polyline = list(_reload(doc).modelspace().query("POLYLINE"))[0]
        return (polyline.dxf.flags, polyline.dxf.get("smooth_type", 0),
                [v.dxf.flags for v in polyline.vertices])

    def test_frame_and_added_points_are_marked(self):
        splined = ("spline_control", "spline_fit", "spline_fit", "spline_control")
        self.assertEqual(self._rebuilt("k2dQuadSplinePoly", *splined), (4, 5, [16, 8, 8, 16]))
        self.assertEqual(self._rebuilt("k2dCubicSplinePoly", *splined), (4, 6, [16, 8, 8, 16]))
        self.assertEqual(self._rebuilt("k2dFitCurvePoly", None, "curve_fit", None),
                         (2, 0, [0, 1, 0]))

    def test_a_simple_polyline_has_no_marks(self):
        self.assertEqual(self._rebuilt("k2dSimplePoly", None, None), (0, 0, [0, 0]))


class Issue85PolylinePlaneTest(unittest.TestCase):
    PLANES = {
        "tilted": ([0.0, 0.6, 0.8], 30.0, [[0.0, 18.0, 24.0], [-10.0, 18.0, 24.0],
                                           [-10.0, 14.0, 27.0]]),
        "mirrored": ([0.0, 0.0, -1.0], 5.0, [[-10.0, 20.0, -5.0], [-300.0, 20.0, -5.0]]),
    }

    def _points(self, kind, dxftype, cls):
        for normal, elevation, points in self.PLANES.values():
            doc, _ = build_dxf_from_ir(_ir([
                _ent(kind, {"vertices": [{"point": p, "bulge": 0.5} for p in points],
                            "closed": False, "normal": normal, "elevation": elevation},
                     **{"class": cls})]))
            yield list(_reload(doc).modelspace().query(dxftype))[0], normal, points

    def _assert_same(self, entity, normal, got, points):
        self.assertTrue(entity.dxf.extrusion.isclose(normal))
        for a, b in zip(got, points, strict=True):
            self.assertTrue(a.isclose(b), (a, b))

    def test_lwpolyline_comes_back_on_its_own_plane(self):
        for entity, normal, points in self._points("lwpolyline", "LWPOLYLINE", "AcDbPolyline"):
            self._assert_same(entity, normal, list(entity.vertices_in_wcs()), points)

    def test_2d_polyline_comes_back_on_its_own_plane(self):
        for entity, normal, points in self._points("polyline", "POLYLINE", "AcDb2dPolyline"):
            self._assert_same(entity, normal, list(entity.points_in_wcs()), points)


class Issue85PlaneOfEveryKindTest(unittest.TestCase):
    WALL = [0.0, -1.0, 0.0]
    AT, AT_ON_THE_WALL = [10.0, -7.0, 30.0], (10.0, 30.0, 7.0)

    def _entities(self, *entities, blocks=()):
        doc, report = build_dxf_from_ir(_ir(
            [*entities], block_definitions=[{"name": name, "def_entities": members}
                                            for name, members in blocks]))
        self.assertEqual(report.total_errors + report.total_skipped, 0, report.to_dict())
        doc = _reload(doc)
        return doc, list(doc.modelspace())

    def _assert_at(self, entity, attribute, expected, extrusion=WALL):
        self.assertTrue(entity.dxf.extrusion.isclose(extrusion), entity.dxftype())
        self.assertTrue(entity.dxf.get(attribute).isclose(expected),
                        (entity.dxftype(), entity.dxf.get(attribute)))

    def test_single_points_are_written_on_the_plane(self):
        kinds = {
            "arc": ({"center": self.AT, "radius": 5.0, "start_angle": 0.2, "end_angle": 1.0},
                    "center"),
            "circle": ({"center": self.AT, "radius": 5.0}, "center"),
            "text": ({"position": self.AT, "text": "A", "height": 2.0}, "insert"),
            "block_reference": ({"position": self.AT, "block_name": "B"}, "insert"),
        }
        for kind, (geometry, attribute) in kinds.items():
            _, (entity,) = self._entities(_ent(kind, {**geometry, "normal": self.WALL}),
                                          blocks=[("B", [])])
            self._assert_at(entity, attribute, self.AT_ON_THE_WALL)

    def test_alignment_point_of_text_is_on_the_plane(self):
        _, (text,) = self._entities(_ent("text", {
            "position": [0.0, -7.0, 0.0], "alignment_point": self.AT, "text": "A",
            "is_default_alignment": False, "horizontal_mode": 1, "vertical_mode": 2,
            "normal": self.WALL}))
        self._assert_at(text, "align_point", self.AT_ON_THE_WALL)

    def test_mtext_keeps_its_world_point_and_gets_the_plane(self):
        _, (mtext,) = self._entities(_ent("mtext", {
            "position": self.AT, "text": "A", "height": 2.0, "rotation": 0.5,
            "normal": self.WALL}))
        self._assert_at(mtext, "insert", self.AT)

    def test_hatch_keeps_its_plane_and_height(self):
        square = [{"point": [x, y, 7.0], "bulge": 0.0} for x, y in ((0, 0), (9, 0), (9, 9))]
        _, (hatch,) = self._entities(_ent("hatch", {
            "is_solid_fill": True, "loops": [{"vertices": square, "closed": True}],
            "elevation": 7.0, "normal": self.WALL}))
        self._assert_at(hatch, "elevation", (0.0, 0.0, 7.0))

    def test_solid_and_trace_stay_on_the_plane_of_their_corners(self):
        corners = {"p0": [0.0, -7.0, 0.0], "p1": [9.0, -7.0, 0.0],
                   "p2": [0.0, -7.0, 5.0], "p3": [9.0, -7.0, 6.0]}
        for kind in ("solid", "trace"):
            _, (entity,) = self._entities(_ent(kind, corners))
            self.assertEqual({round(p.z, 9) for p in entity.vertices()}, {7.0})
            for got, key in zip(entity.wcs_vertices(), ("p0", "p1", "p3", "p2"), strict=True):
                self.assertTrue(got.isclose(corners[key]), (kind, key, got))

    def test_wipeout_stays_on_its_plane(self):
        _, (wipeout,) = self._entities(_ent("wipeout", {
            "origin": self.AT, "u_vector": [30.0, 0.0, 0.0], "v_vector": [0.0, 0.0, 15.0],
            "image_size": [1.0, 1.0], "clip_boundary": [[-0.5, 0.5], [0.5, 0.5], [0.5, -0.5]]}))
        self.assertEqual([tuple(wipeout.dxf.get(key)) for key in ("insert", "u_pixel", "v_pixel")],
                         [tuple(self.AT), (30.0, 0.0, 0.0), (0.0, 0.0, 15.0)])
        self.assertEqual([tuple(p) for p in wipeout.boundary_path[:3]],
                         [(-0.5, 0.5), (0.5, 0.5), (0.5, -0.5)])

    def test_attributes_stand_where_they_stood(self):
        for normal, expected in ((self.WALL, self.AT_ON_THE_WALL), ([0.0, 0.0, 1.0], self.AT)):
            doc, (insert,) = self._entities(
                _ent("block_reference", {
                    "position": [0.0, 0.0, 0.0], "block_name": "B", "normal": normal,
                    "attributes": [{"tag": "T", "value": "V", "position": self.AT,
                                    "height": 2.0, "rotation": 0.5}]}),
                blocks=[("B", [_ent("attribute", {
                    "tag": "T", "text": "D", "position": self.AT, "height": 2.0,
                    "rotation": 0.5, "normal": normal}, space="block")])])
            for words in (insert.attribs[0], list(doc.blocks.get("B"))[0]):
                self._assert_at(words, "insert", expected, normal)
                self.assertAlmostEqual(words.dxf.rotation, math.degrees(0.5))

    def test_elliptical_arc_keeps_its_ends(self):
        for angle in (0.3, 2.0, 4.0, math.tau):
            _, (ellipse,) = self._entities(_ent("ellipse", {
                "center": [0.0, 0.0, 0.0], "major_axis": [10.0, 0.0, 0.0], "radius_ratio": 0.4,
                "start_angle": 0.0, "end_angle": angle, "normal": [0.0, 0.0, 1.0]}))
            self.assertAlmostEqual(ellipse.dxf.start_param, 0.0)
            self.assertTrue(ellipse.end_point.normalize().isclose(
                (math.cos(angle), math.sin(angle)), abs_tol=1e-9))


class Issue62MultileaderTest(unittest.TestCase):
    TEXT = "\\A1;{\\fDotumChe|b0|i0|c129|p49;annotation}"

    def _multileader_ir(self, text=TEXT):
        return _ir([
            _ent("leader",
                 {"vertices": [[42718.04, -1081835.54, 0.0],
                               [42718.04, -1093485.009, 0.0]],
                  "text": text, "height": 250.0},
                 layer="AA-FLXK", dxf_name="MULTILEADER")])

    def test_multileader_is_not_downgraded_to_leader(self):
        doc, report = build_dxf_from_ir(self._multileader_ir())
        modelspace = _reload(doc).modelspace()
        self.assertEqual(len(list(modelspace.query("MULTILEADER"))), 1)
        self.assertEqual(len(list(modelspace.query("LEADER"))), 0)
        self.assertEqual(report.added["leader"], 1)

    def test_multileader_text_survives_the_roundtrip(self):
        doc, _ = build_dxf_from_ir(self._multileader_ir())
        ml = list(_reload(doc).modelspace().query("MULTILEADER"))[0]
        self.assertEqual(ml.context.mtext.default_content, self.TEXT)

    def test_multileader_vertex_count_is_not_inflated_by_a_synthesized_landing(self):
        doc, _ = build_dxf_from_ir(self._multileader_ir())
        ml = list(_reload(doc).modelspace().query("MULTILEADER"))[0]
        self.assertEqual(ml.dxf.has_landing, 0)
        leader_lines = [line for leader in ml.context.leaders for line in leader.lines]
        self.assertEqual(len(leader_lines), 1)
        self.assertEqual(len(leader_lines[0].vertices), 2)
        for leader in ml.context.leaders:
            self.assertEqual(leader.has_last_leader_line, 0)

    def test_multileader_points_from_the_arrow_to_the_text(self):
        doc, _ = build_dxf_from_ir(self._multileader_ir())
        ml = list(_reload(doc).modelspace().query("MULTILEADER"))[0]
        arrow, landing = ml.context.leaders[0].lines[0].vertices
        self.assertTrue(arrow.isclose((42718.04, -1081835.54)))
        self.assertTrue(landing.isclose((42718.04, -1093485.009)))
        self.assertTrue(ml.context.mtext.insert.isclose(landing))


class Issue86TraceAndEmptyMultileaderTest(unittest.TestCase):
    def test_trace_stays_a_trace(self):
        corners = {"p0": [66.83, 113.42, 0.0], "p1": [96.83, 113.42, 0.0],
                   "p2": [66.83, 189.7, 0.0], "p3": [96.83, 189.7, 0.0]}
        doc, report = build_dxf_from_ir(_ir([_ent("trace", corners)]))
        trace = list(_reload(doc).modelspace().query("TRACE"))[0]
        self.assertEqual([list(p) for p in trace.wcs_vertices()],
                         [corners[k] for k in ("p0", "p1", "p3", "p2")])
        self.assertEqual(report.total_skipped, 0)

    def test_multileader_without_text_stays_a_multileader(self):
        doc, report = build_dxf_from_ir(_ir([
            _ent("leader", {"vertices": [[60.0, 0.0, 0.0], [70.0, 10.0, 0.0]]},
                 dxf_name="MULTILEADER")]))
        modelspace = _reload(doc).modelspace()
        self.assertEqual([e.dxftype() for e in modelspace], ["MULTILEADER"])
        self.assertEqual(modelspace[0].dxf.content_type, 0)
        self.assertIsNone(modelspace[0].context.mtext)
        self.assertEqual(report.added["multileader_without_text"], 1)


class Issue86MultileaderContentTest(unittest.TestCase):
    def _rebuilt(self, geometry, **ir):
        doc, report = build_dxf_from_ir(_ir([_ent("leader", geometry, dxf_name="MULTILEADER")], **ir))
        self.assertEqual(report.total_errors, 0)
        return _reload(doc), report

    def test_a_block_is_shown_at_its_place_with_its_values(self):
        definition = {"name": "TAG", "origin": [0, 0, 0], "def_entities": [
            _ent("circle", {"center": [0, 0, 0], "radius": 5.0}),
            _ent("attribute", {"tag": "NO", "prompt": "No.", "text": "?", "height": 2.0,
                               "position": [-2, -1, 0]}, **{"class": "AcDbAttributeDefinition"})]}
        doc, report = self._rebuilt({
            "vertices": [[90, 40, 7], [104, 50, 7]],
            "leaders": [{"landing": [6, 0, 0], "lines": [[[90, 40, 7], [104, 50, 7]]]}],
            "content": {"type": "block", "block_name": "TAG", "position": [120, 50, 7],
                        "rotation": 0.5, "scale": [2, 2, 2],
                        "attributes": [{"tag": "NO", "value": "A1"}]}},
            block_definitions=[definition])
        ml = doc.modelspace()[0]
        block, leader = ml.context.block, ml.context.leaders[0]
        self.assertEqual((ml.dxf.content_type, ml.context.mtext), (1, None))
        self.assertEqual(doc.entitydb[block.block_record_handle].dxf.name, "TAG")
        self.assertEqual((tuple(block.insert), tuple(block.scale), block.rotation),
                         ((120, 50, 7), (2, 2, 2), 0.5))
        self.assertEqual([a.text for a in ml.block_attribs], ["A1"])
        self.assertEqual((tuple(leader.last_leader_point), tuple(leader.dogleg_vector),
                          leader.dogleg_length), ((104, 50, 7), (1, 0, 0), 6))
        self.assertEqual(report.added["multileader_without_text"], 0)

    def test_every_line_of_every_leader_is_drawn_once(self):
        doc, _ = self._rebuilt({
            "text": "BOTH SIDES", "height": 2.5,
            "vertices": [[0, 40, 0], [15, 48, 0], [0, 60, 0], [5, 55, 0], [15, 48, 0],
                         [80, 40, 0], [46, 48, 0]],
            "leaders": [{"landing": [4, 0, 0], "lines": [[[0, 40, 0], [15, 48, 0]],
                                                         [[0, 60, 0], [5, 55, 0], [15, 48, 0]]]},
                        {"landing": [-4, 0, 0], "lines": [[[80, 40, 0], [46, 48, 0]]]}],
            "content": {"type": "text", "position": [42, 50, 0], "rotation": 0,
                        "attachment_point": 3, "width": 30}})
        context = doc.modelspace()[0].context
        self.assertEqual([[(line.index, [tuple(v) for v in line.vertices]) for line in leader.lines]
                          for leader in context.leaders],
                         [[(0, [(0, 40, 0)]), (1, [(0, 60, 0), (5, 55, 0)])], [(2, [(80, 40, 0)])]])
        self.assertEqual((tuple(context.mtext.insert), context.mtext.alignment,
                          context.text_align_type, context.mtext.width), ((42, 50, 0), 3, 2, 30))

    def test_a_block_that_is_not_defined_leaves_the_lines(self):
        doc, report = self._rebuilt({
            "vertices": [[0, 0, 0], [9, 9, 0]], "leaders": [{"lines": [[[0, 0, 0], [9, 9, 0]]]}],
            "content": {"type": "block", "block_name": "GONE", "position": [12, 9, 0]}})
        self.assertEqual(doc.modelspace()[0].dxf.content_type, 0)
        self.assertEqual(report.skipped["multileader:block_not_defined"], 1)


class WhatAutocadAsksForTest(unittest.TestCase):
    def test_a_hatch_with_a_derived_loop_has_a_pixel_size(self):
        def hatch(loop_type):
            square = [[0, 0, 0], [1, 0, 0], [1, 1, 0], [0, 1, 0]]
            return _ent("hatch", {"pattern_name": "SOLID", "is_solid_fill": True,
                                  "loops": [{"loop_type": loop_type, "vertices": square}]})
        doc, _ = build_dxf_from_ir(_ir([hatch(7), hatch(3)]))
        derived, plain = _reload(doc).modelspace()
        self.assertEqual((derived.dxf.pixel_size, plain.dxf.hasattr("pixel_size")), (1.0, False))

    def test_a_dimension_style_keeps_its_variables(self):
        doc, report = build_dxf_from_ir(_ir(symbol_tables={"dim_styles": [
            {"name": "Standard", "handle": "27", "dimtxt": 0.18, "dimtoh": True, "dimdsep": ".",
             "dimjogang": math.pi / 4}]}))
        style = _reload(doc).dimstyles.get("Standard").dxf
        self.assertEqual((style.dimtxt, style.dimtoh, style.dimdsep), (0.18, 1, 46))
        self.assertAlmostEqual(style.dimjogang, 45.0)
        self.assertEqual(dict(report.errors), {})

    def test_a_dimension_style_points_at_the_block_of_the_drawing_and_no_handle_passes_the_seed(self):
        doc, _ = build_dxf_from_ir(_ir(
            symbol_tables={"dim_styles": [{"name": "Standard", "dimblk": "DOT", "dimldrblk": "Open30"}]},
            block_definitions=[{"name": name, "def_entities": []} for name in ("DOT", "Open30")]))
        back = _reload(doc)
        style = back.dimstyles.get("Standard").dxf
        self.assertEqual((style.dimblk, style.dimldrblk), ("DOT", "Open30"))
        self.assertNotIn("_DOT", back.blocks)
        self.assertLess(max(int(handle, 16) for handle in doc.entitydb), int(doc.header["$HANDSEED"], 16))

    def test_a_caret_is_written_the_way_dxf_spells_it(self):
        words = {"text": "2^J", "position": [0, 0, 0], "height": 1}
        tag = _ent("attribute", {**words, "tag": "NO", "prompt": "a^"}, space="block")
        door = {"block_name": "DOOR", "position": [0, 0, 0], "attributes": [{"tag": "NO", "value": "2^J", "position": [0, 0, 0]}]}
        doc, _ = build_dxf_from_ir(_ir(
            [_ent("text", words), _ent("mtext", words), _ent("block_reference", door),
             _ent("leader", {"vertices": [[0, 0, 0], [5, 5, 0]], "text": "2^J", "height": 1}, dxf_name="MULTILEADER")],
            block_definitions=[{"name": "DOOR", "def_entities": [tag]}]))
        text, mtext, insert, leader = doc.modelspace()
        (attdef,) = doc.blocks.get("DOOR")
        self.assertEqual([text.dxf.text, mtext.text, insert.attribs[0].dxf.text, leader.context.mtext.default_content,
                          attdef.dxf.text, attdef.dxf.prompt], ["2^ J"] * 5 + ["a^ "])


class Issue55HatchEllipseArcTest(unittest.TestCase):
    MAJOR_RADIUS = 5000.0
    MINOR_RADIUS = 2000.0

    def _hatch_ir(self, edges, *, loop_extra=None):
        loop = {"index": 0, "loop_type": 1, "closed": True, "status": "ok",
                "edges": edges}
        loop.update(loop_extra or {})
        return _ir([_ent("hatch", {"pattern_name": "SOLID", "is_solid_fill": True,
                                   "loops": [loop]}, layer="0")])

    def _unit_axis_ellipse_edge(self):
        return {"type": "ellipse_arc", "center": [0.0, 0.0],
                "major_axis": [1.0, 0.0],
                "major_radius": self.MAJOR_RADIUS,
                "minor_radius": self.MINOR_RADIUS,
                "start_angle": 0.0, "end_angle": math.pi,
                "counterclockwise": True}

    @staticmethod
    def _ellipse_edges(hatch):
        return [e for e in hatch.paths[0].edges if type(e).__name__ == "EllipseEdge"]

    def test_ellipse_arc_loop_is_not_dropped(self):
        doc, report = build_dxf_from_ir(self._hatch_ir([self._unit_axis_ellipse_edge()]))
        hatches = list(_reload(doc).modelspace().query("HATCH"))
        self.assertEqual(len(hatches), 1)
        self.assertEqual(report.added["hatch"], 1)
        self.assertEqual(report.skipped["hatch:hatch_no_boundary"], 0)

    def test_ellipse_arc_keeps_its_real_size_and_ratio(self):
        doc, _ = build_dxf_from_ir(self._hatch_ir([self._unit_axis_ellipse_edge()]))
        hatch = list(_reload(doc).modelspace().query("HATCH"))[0]
        edges = self._ellipse_edges(hatch)
        self.assertEqual(len(edges), 1)
        edge = edges[0]
        self.assertAlmostEqual(math.hypot(edge.major_axis[0], edge.major_axis[1]),
                               self.MAJOR_RADIUS, places=6)
        self.assertAlmostEqual(edge.ratio, self.MINOR_RADIUS / self.MAJOR_RADIUS,
                               places=9)
        self.assertAlmostEqual(edge.end_angle, 180.0, places=6)

    def test_full_length_major_dialect_gives_the_same_geometry(self):
        doc, _ = build_dxf_from_ir(self._hatch_ir([{
            "type": "ellipse", "center": [0.0, 0.0],
            "major": [self.MAJOR_RADIUS, 0.0],
            "ratio": self.MINOR_RADIUS / self.MAJOR_RADIUS,
            "start_angle": 0.0, "end_angle": math.pi, "ccw": True}]))
        edge = self._ellipse_edges(list(_reload(doc).modelspace().query("HATCH"))[0])[0]
        self.assertAlmostEqual(math.hypot(edge.major_axis[0], edge.major_axis[1]),
                               self.MAJOR_RADIUS, places=6)
        self.assertAlmostEqual(edge.ratio, self.MINOR_RADIUS / self.MAJOR_RADIUS,
                               places=9)

    def test_unrecognized_edge_type_is_counted(self):
        doc, report = build_dxf_from_ir(self._hatch_ir([
            {"type": "line", "start": [0.0, 0.0], "end": [10.0, 0.0]},
            {"type": "line", "start": [10.0, 0.0], "end": [10.0, 10.0]},
            {"type": "helix_edge_from_the_future", "start": [10.0, 10.0]},
        ]))
        self.assertEqual(report.skipped["hatch_edge:helix_edge_from_the_future"], 1)
        self.assertEqual(report.added["hatch"], 1)
        self.assertEqual(len(list(_reload(doc).modelspace().query("HATCH"))), 1)

    def test_boundaryless_hatch_is_dropped_and_reported(self):
        doc, report = build_dxf_from_ir(self._hatch_ir([
            {"type": "helix_edge_from_the_future", "start": [0.0, 0.0]}]))
        self.assertEqual(len(list(_reload(doc).modelspace().query("HATCH"))), 0)
        self.assertEqual(report.skipped["hatch:hatch_no_boundary"], 1)
        self.assertEqual(report.added["hatch"], 0)

    def test_polyline_boundary_loop_still_works(self):
        doc, report = build_dxf_from_ir(_ir([_ent("hatch", {
            "pattern_name": "SOLID", "is_solid_fill": True,
            "loops": [{"index": 0, "loop_type": 3, "closed": True,
                       "vertices": [{"point": [0.0, 0.0, 0.0]},
                                    {"point": [10.0, 0.0, 0.0]},
                                    {"point": [10.0, 10.0, 0.0]}]}]})]))
        hatch = list(_reload(doc).modelspace().query("HATCH"))[0]
        self.assertEqual(len(hatch.paths[0].vertices), 3)
        self.assertTrue(hatch.paths[0].is_closed)
        self.assertEqual(report.added["hatch"], 1)


if __name__ == "__main__":
    unittest.main()
