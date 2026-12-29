#!/usr/bin/env python3
from __future__ import annotations

import copy
import json
import unittest


def _line_entity(handle, start, end, layer="0"):
    return {
        "handle": handle, "class": "AcDbLine", "dxf_name": "LINE",
        "owner_handle": "1F", "space": "model", "layer": layer,
        "bbox": [start[0], start[1], start[2], end[0], end[1], end[2]],
        "geometry": {"kind": "line", "start": list(start), "end": list(end)},
        "source": {"extractor": "test", "decoded": True},
    }


def _ir(entities):
    return {
        "schema": "autocad_mcp.dwg_graph_ir.v1",
        "entities": entities,
        "diagnostics": {"entity_count": len(entities)},
    }


class TestGeometryBasisRehandle(unittest.TestCase):
    def test_geometry_diff_zero_on_rehandle(self):
        import cad_diff
        pre = _ir([_line_entity("AAA", (0, 0, 0), (10, 5, 0))])
        post = _ir([_line_entity("ZZZ", (0, 0, 0), (10, 5, 0))])
        diff = cad_diff.compute_diff(pre, post, comparison_basis="geometry")
        self.assertEqual(diff["diagnostics"]["comparison_basis"], "geometry")
        self.assertEqual(diff["summary"]["added"], 0)
        self.assertEqual(diff["summary"]["removed"], 0)
        self.assertEqual(diff["summary"]["modified"], 0)
        self.assertEqual(diff["summary"]["unchanged"], 1)
        self.assertEqual(diff["changed_handles"], [])


    def test_an_insert_is_the_same_when_only_its_block_has_another_handle(self):
        import cad_diff

        def insert(handle, block):
            geometry = {"kind": "block_reference", "position": [1.0, 2.0, 0.0], "block_name": "DOOR", "block_record_handle": block, "loops": [{"source_handles": [block]}]}
            return {**_line_entity(handle, (0, 0, 0), (1, 1, 0)), "dxf_name": "INSERT", "geometry": geometry}

        diff = cad_diff.compute_diff(_ir([insert("AAA", "1F")]), _ir([insert("ZZZ", "2E")]), comparison_basis="geometry")
        self.assertEqual((diff["summary"]["modified"], diff["summary"]["unchanged"]), (0, 1))


class TestGeometryBasisManyLeftovers(unittest.TestCase):
    def test_three_thousand_lines_that_all_moved_are_compared_in_seconds(self):
        import time
        import cad_diff

        def lines(first, shift):
            return _ir([_line_entity("%X" % (first + i * 7919 % 3000), (i * 3 + shift, 0, 0), (i * 3 + shift, 9, 0))
                        for i in range(3000)])

        for shift, modified in ((4e-7, 0), (1.0, 3000)):
            start = time.perf_counter()
            diff = cad_diff.compute_diff(lines(0x100, 0.0), lines(0x100000, shift), comparison_basis="geometry")
            self.assertEqual(diff["summary"]["modified"], modified)
            self.assertLess(time.perf_counter() - start, 10)


class TestGeometryBasisCoordShift(unittest.TestCase):
    def test_geometry_diff_detects_coord_shift(self):
        import cad_diff
        pre = _ir([_line_entity("AAA", (0, 0, 0), (10, 5, 0))])
        post = _ir([_line_entity("ZZZ", (0, 0, 0), (10, 5.5, 0))])
        diff = cad_diff.compute_diff(pre, post, comparison_basis="geometry")
        self.assertEqual(diff["summary"]["added"], 0)
        self.assertEqual(diff["summary"]["removed"], 0)
        self.assertEqual(diff["summary"]["modified"], 1)
        self.assertEqual(diff["summary"]["unchanged"], 0)
        self.assertEqual(len(diff["changed_handles"]), 1)
        rec = diff["changed_handles"][0]
        self.assertEqual(rec["change"], "modified")
        fields = [f["field"] for f in rec["fields"]]
        self.assertIn("geometry", fields)


class TestGeometryBasisWithinTolerance(unittest.TestCase):
    def test_geometry_diff_within_tolerance_is_equal(self):
        import cad_diff
        pre = _ir([_line_entity("AAA", (0, 0, 0), (10, 5, 0))])
        post = _ir([_line_entity("ZZZ", (0, 0, 0), (10, 5 + 1e-9, 0))])
        diff = cad_diff.compute_diff(pre, post, comparison_basis="geometry")
        self.assertEqual(diff["summary"]["added"], 0)
        self.assertEqual(diff["summary"]["removed"], 0)
        self.assertEqual(diff["summary"]["modified"], 0)
        self.assertEqual(diff["summary"]["unchanged"], 1)
        self.assertEqual(diff["changed_handles"], [])


class TestHandleBasisRegression(unittest.TestCase):
    def test_handle_basis_regression(self):
        import cad_diff
        import ir_builder
        pre = ir_builder.make_fixture_ir()
        post = copy.deepcopy(pre)
        for e in post["entities"]:
            if e["handle"] == "2A7":
                e["layer"] = "MOVED"

        default_basis_diff = cad_diff.compute_diff(pre, post)
        explicit_basis_diff = cad_diff.compute_diff(pre, post, comparison_basis="handle")

        self.assertEqual(default_basis_diff["diagnostics"]["comparison_basis"], "handle")
        self.assertEqual(default_basis_diff["summary"]["modified"], 1)
        self.assertEqual(default_basis_diff["summary"]["added"], 0)
        self.assertEqual(default_basis_diff["summary"]["removed"], 0)
        self.assertEqual(
            json.dumps(default_basis_diff, sort_keys=True, ensure_ascii=False),
            json.dumps(explicit_basis_diff, sort_keys=True, ensure_ascii=False),
        )


if __name__ == "__main__":
    unittest.main()
