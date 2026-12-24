#!/usr/bin/env python3
from __future__ import annotations

import copy
import json
import unittest


def _gate():
    import cad_refintegrity_gate
    return cad_refintegrity_gate


class TestCorrectRoundtripPasses(unittest.TestCase):
    def setUp(self):
        self.gate = _gate()
        self.pre = self.gate.make_fixture_pre_ir()
        self.post = self.gate.make_regenerated_ir(self.pre)
        self.report = self.gate.check_reference_integrity(self.pre, self.post)

    def test_handles_were_actually_reissued(self):
        pre_hatch = next(e for e in self.pre["entities"] if e["dxf_name"] == "HATCH")
        post_hatch = next(e for e in self.post["entities"] if e["dxf_name"] == "HATCH")
        self.assertNotEqual(pre_hatch["handle"], post_hatch["handle"])
        pre_boundary = pre_hatch["geometry"]["loops"][0]["boundary_handles"][0]
        post_boundary = post_hatch["geometry"]["loops"][0]["boundary_handles"][0]
        self.assertNotEqual(pre_boundary, post_boundary)

    def test_overall_status_pass(self):
        self.assertEqual(self.report["schema"], "autocad_mcp.cad_refintegrity_gate.v1")
        self.assertEqual(self.report["status"], "pass")
        self.assertEqual(self.report["summary"]["failed"], 0)
        self.assertGreater(self.report["summary"]["checked"], 0)
        self.assertEqual(self.report["violations"], [])

    def test_all_four_categories_checked_and_clean(self):
        cats = self.report["categories"]
        for cat in ("hatch_boundary", "field_object", "group_member", "dictionary_entry"):
            self.assertIn(cat, cats)
            self.assertEqual(cats[cat]["failed"], 0, "%s must not fail on a correct roundtrip" % cat)
            self.assertGreater(cats[cat]["checked"], 0, "%s should have been exercised" % cat)

    def test_reference_integrity_ok_true(self):
        self.assertTrue(self.gate.reference_integrity_ok(self.pre, self.post))

    def test_deterministic_rerun(self):
        report2 = self.gate.check_reference_integrity(self.pre, self.post)
        self.assertEqual(
            json.dumps(self.report, sort_keys=True, ensure_ascii=False),
            json.dumps(report2, sort_keys=True, ensure_ascii=False),
            "check_reference_integrity is not deterministic across runs",
        )

    def test_group_member_reordering_is_not_a_failure(self):
        reordered = copy.deepcopy(self.post)
        grp = reordered["groups"][0]
        grp["members"] = list(reversed(grp["members"]))
        report = self.gate.check_reference_integrity(self.pre, reordered)
        self.assertEqual(report["categories"]["group_member"]["failed"], 0)
        self.assertEqual(report["status"], "pass")


class TestMisRewiredHatchBoundaryFails(unittest.TestCase):
    def setUp(self):
        self.gate = _gate()
        self.pre = self.gate.make_fixture_pre_ir()
        self.post_bad = self.gate.make_regenerated_ir(self.pre, break_category="hatch_boundary")
        self.report = self.gate.check_reference_integrity(self.pre, self.post_bad)

    def test_overall_status_fail(self):
        self.assertEqual(self.report["status"], "fail")
        self.assertGreaterEqual(self.report["summary"]["failed"], 1)

    def test_hatch_boundary_category_failed(self):
        cat = self.report["categories"]["hatch_boundary"]
        self.assertEqual(cat["checked"], 1)
        self.assertEqual(cat["failed"], 1)
        self.assertEqual(cat["matched"], 0)

    def test_violation_identifies_the_hatch(self):
        violations = [v for v in self.report["violations"] if v["category"] == "hatch_boundary"]
        self.assertEqual(len(violations), 1)
        self.assertIn("hHATCH", violations[0]["source_label"])

    def test_other_categories_unaffected(self):
        cats = self.report["categories"]
        for cat in ("field_object", "group_member", "dictionary_entry"):
            self.assertEqual(cats[cat]["failed"], 0,
                            "breaking hatch_boundary must not spuriously fail %s" % cat)

    def test_reference_integrity_ok_false(self):
        self.assertFalse(self.gate.reference_integrity_ok(self.pre, self.post_bad))


class TestMisRewiredOtherCategoriesFail(unittest.TestCase):
    def setUp(self):
        self.gate = _gate()
        self.pre = self.gate.make_fixture_pre_ir()

    def _check(self, category):
        post_bad = self.gate.make_regenerated_ir(self.pre, break_category=category)
        return self.gate.check_reference_integrity(self.pre, post_bad)

    def test_field_object_mismatch_detected(self):
        report = self._check("field_object")
        self.assertEqual(report["status"], "fail")
        self.assertEqual(report["categories"]["field_object"]["failed"], 1)
        self.assertEqual(report["categories"]["hatch_boundary"]["failed"], 0)

    def test_group_member_mismatch_detected(self):
        report = self._check("group_member")
        self.assertEqual(report["status"], "fail")
        self.assertEqual(report["categories"]["group_member"]["failed"], 1)
        self.assertEqual(report["categories"]["group_member"]["matched"], 1)

    def test_dictionary_entry_mismatch_detected(self):
        report = self._check("dictionary_entry")
        self.assertEqual(report["status"], "fail")
        self.assertEqual(report["categories"]["dictionary_entry"]["failed"], 1)

    def test_unknown_break_category_raises(self):
        with self.assertRaises(ValueError):
            self.gate.make_regenerated_ir(self.pre, break_category="not_a_real_category")


class TestNoFakeSuccessEdgeCases(unittest.TestCase):
    def setUp(self):
        self.gate = _gate()

    def _bare_ir(self):
        return {
            "schema": "autocad_mcp.dwg_graph_ir.v1",
            "source": {}, "database": {},
            "symbol_tables": {"layers": [{"name": "0"}]},
            "entities": [{
                "handle": "P1", "class": "AcDbLine", "dxf_name": "LINE",
                "owner_handle": "1F", "space": "model", "layer": "0",
                "bbox": [0, 0, 0, 1, 0, 0],
                "geometry": {"kind": "line", "start": [0, 0, 0], "end": [1, 0, 0]},
                "source": {"extractor": "test", "decoded": True},
            }],
            "diagnostics": {"entity_count": 1, "warnings": [], "errors": [], "coverage": {}},
        }

    def test_no_modelled_references_is_skipped_not_pass(self):
        ir = self._bare_ir()
        report = self.gate.check_reference_integrity(ir, copy.deepcopy(ir))
        self.assertEqual(report["status"], "skipped")
        self.assertEqual(report["summary"]["checked"], 0)
        self.assertEqual(report["summary"]["failed"], 0)
        self.assertTrue(self.gate.reference_integrity_ok(ir, copy.deepcopy(ir)))

    def test_unresolvable_target_is_unverifiable_not_matched(self):
        pre = self.gate.make_fixture_pre_ir()
        for ent in pre["entities"]:
            if ent["dxf_name"] == "HATCH":
                ent["geometry"]["loops"][0]["boundary_handles"] = ["GHOST_HANDLE_404"]
        post = copy.deepcopy(pre)
        report = self.gate.check_reference_integrity(pre, post)
        cat = report["categories"]["hatch_boundary"]
        self.assertEqual(cat["checked"], 0, "an unresolvable target must not be counted as checked")
        self.assertEqual(cat["unverifiable"], 1)
        self.assertTrue(any("GHOST_HANDLE_404" in w for w in report["warnings"]))

    def test_status_blocked_when_the_only_reference_is_unresolvable(self):
        ir = self._bare_ir()
        ir["entities"].append({
            "handle": "HZ", "class": "AcDbHatch", "dxf_name": "HATCH",
            "owner_handle": "1F", "space": "model", "layer": "0",
            "bbox": [0, 0, 0, 0, 0, 0],
            "geometry": {"kind": "hatch", "loops": [
                {"associative": True, "boundary_handles": ["GHOST_HANDLE_404"]},
            ]},
            "source": {"extractor": "test", "decoded": True},
        })
        report = self.gate.check_reference_integrity(ir, copy.deepcopy(ir))
        self.assertEqual(report["status"], "blocked")
        self.assertEqual(report["summary"]["checked"], 0)

    def test_unresolvable_field_host_is_unverifiable(self):
        pre = self.gate.make_fixture_pre_ir()
        pre["fields"][0]["host_handle"] = "GHOST_HOST_404"
        post = copy.deepcopy(pre)
        report = self.gate.check_reference_integrity(pre, post)
        self.assertEqual(report["categories"]["field_object"]["unverifiable"], 1)
        self.assertEqual(report["categories"]["field_object"]["checked"], 0)


class TestSelfDemoAndCLI(unittest.TestCase):
    def test_selftest_returns_zero(self):
        gate = _gate()
        self.assertEqual(gate._selftest(), 0)


if __name__ == "__main__":
    unittest.main()
