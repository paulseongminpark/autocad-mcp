#!/usr/bin/env python3
from __future__ import annotations

import copy
import json
import os
import unittest

from places import ROOT
_REPO = str(ROOT)

_SCHEMAS = os.path.join(_REPO, "schemas")
_JSON_ENCODING = "utf-8-sig"


def _load_json(path):
    with open(path, "r", encoding=_JSON_ENCODING) as fh:
        return json.load(fh)


def _try_import_jsonschema():
    try:
        import jsonschema
        return jsonschema
    except Exception:
        return None


def _base_ir():
    import ir_builder
    return ir_builder.make_fixture_ir()


def _add_circle(ir, handle="2FF"):
    ents = ir["entities"]
    ents.append({
        "handle": handle, "class": "AcDbCircle", "dxf_name": "CIRCLE",
        "owner_handle": ents[0].get("owner_handle", ""), "space": "model",
        "layer": "NEWLAYER",
        "bbox": [98.0, 98.0, 0.0, 102.0, 102.0, 0.0],
        "geometry": {"kind": "circle", "center": [100.0, 100.0, 0.0], "radius": 2.0},
        "source": {"extractor": "test", "decoded": True},
    })
    ir["diagnostics"]["entity_count"] = len(ents)
    return ir


class TestComputeDiffShape(unittest.TestCase):
    def setUp(self):
        import cad_diff
        self.cad_diff = cad_diff
        pre = _base_ir()
        post = copy.deepcopy(pre)
        _add_circle(post, "2FF")
        for e in post["entities"]:
            if e["handle"] == "2A7":
                e["layer"] = "MOVED"
                e["geometry"]["end"] = [99.0, 99.0, 0.0]
        post["entities"] = [e for e in post["entities"] if e["handle"] != "2A9"]
        post["diagnostics"]["entity_count"] = len(post["entities"])
        self.pre, self.post = pre, post
        self.diff = cad_diff.compute_diff(pre, post)

    def test_schema_and_basis(self):
        self.assertEqual(self.diff["schema"], "autocad_mcp.cad_diff.v1")
        self.assertEqual(self.diff["diagnostics"]["comparison_basis"], "handle")
        self.assertTrue(self.diff.get("diff_id"))

    def test_summary_counts(self):
        summ = self.diff["summary"]
        self.assertEqual(summ["added"], 1)
        self.assertEqual(summ["removed"], 1)
        self.assertEqual(summ["modified"], 1)
        self.assertEqual(summ["unchanged"], 1)
        self.assertEqual(summ["created_count"], 1)
        self.assertEqual(summ["deleted_count"], 1)
        self.assertEqual(summ["modified_count"], 1)

    def test_changed_handles_kinds(self):
        by = {(r["handle"], r["change"]) for r in self.diff["changed_handles"]}
        self.assertIn(("2FF", "added"), by)
        self.assertIn(("2A9", "removed"), by)
        self.assertIn(("2A7", "modified"), by)
        self.assertNotIn(("2A8", "modified"), by)

    def test_modified_record_carries_field_delta(self):
        rec = next(r for r in self.diff["changed_handles"]
                   if r["handle"] == "2A7" and r["change"] == "modified")
        fields = [f["field"] for f in rec.get("fields", [])]
        self.assertIn("layer", fields)
        self.assertIn("geometry", fields)
        layer_delta = next(f for f in rec["fields"] if f["field"] == "layer")
        self.assertEqual(layer_delta["before"], "0")
        self.assertEqual(layer_delta["after"], "MOVED")

    def test_changed_handles_deterministic_ordering(self):
        kinds = [r["change"] for r in self.diff["changed_handles"]]
        order = {"added": 0, "removed": 1, "modified": 2}
        self.assertEqual(kinds, sorted(kinds, key=lambda k: order[k]),
                         "changed_handles not ordered added/removed/modified")


class TestComputeDiffClassify(unittest.TestCase):
    def setUp(self):
        import cad_diff
        self.cad_diff = cad_diff

    def test_pure_layer_change(self):
        pre = {"handle": "1", "layer": "0", "dxf_name": "LINE",
               "bbox": [0, 0, 0, 1, 0, 0], "geometry": {"kind": "line"}}
        post = copy.deepcopy(pre)
        post["layer"] = "X"
        self.assertEqual(self.cad_diff.classify_change(pre, post), ["layer"])

    def test_geometry_leaf_is_localized(self):
        pre = {"handle": "1", "layer": "0", "dxf_name": "LINE",
               "bbox": [], "geometry": {"kind": "line", "start": [0, 0, 0],
                                        "end": [1, 0, 0]}}
        post = copy.deepcopy(pre)
        post["geometry"]["end"] = [2, 0, 0]
        fields = self.cad_diff.classify_change(pre, post)
        self.assertIn("geometry", fields)
        self.assertIn("geometry.end", fields)
        self.assertNotIn("geometry.start", fields)

    def test_no_change_is_empty(self):
        e = {"handle": "1", "layer": "0", "dxf_name": "LINE",
             "bbox": [0, 0, 0, 1, 0, 0], "geometry": {"kind": "line"}}
        self.assertEqual(self.cad_diff.classify_change(e, copy.deepcopy(e)), [])


class TestComputeDiffDeterminismAndNoFalsePositive(unittest.TestCase):
    def setUp(self):
        import cad_diff
        self.cad_diff = cad_diff

    def test_identical_irs_yield_zero_changes(self):
        ir = _base_ir()
        diff = self.cad_diff.compute_diff(ir, copy.deepcopy(ir))
        self.assertEqual(diff["summary"]["added"], 0)
        self.assertEqual(diff["summary"]["removed"], 0)
        self.assertEqual(diff["summary"]["modified"], 0)
        self.assertEqual(diff["summary"]["unchanged"], len(ir["entities"]))
        self.assertEqual(diff["changed_handles"], [])

    def test_byte_identical_on_rerun(self):
        pre = _base_ir()
        post = _add_circle(copy.deepcopy(pre), "2FF")
        d1 = self.cad_diff.compute_diff(pre, post)
        d2 = self.cad_diff.compute_diff(pre, post)
        self.assertEqual(
            json.dumps(d1, sort_keys=True, ensure_ascii=False),
            json.dumps(d2, sort_keys=True, ensure_ascii=False),
            "compute_diff is not deterministic across runs",
        )
        self.assertEqual(d1["diff_id"], d2["diff_id"])

    def test_unjoinable_entity_is_recorded_not_matched(self):
        pre = _base_ir()
        post = copy.deepcopy(pre)
        post["entities"].append({"handle": "", "dxf_name": "LINE",
                                 "geometry": {"kind": "line"}})
        diff = self.cad_diff.compute_diff(pre, post)
        self.assertGreaterEqual(diff["diagnostics"]["unjoinable_after"], 1)
        self.assertTrue(diff["diagnostics"]["warnings"])


class TestCadDiffSchemaConforms(unittest.TestCase):
    def setUp(self):
        import cad_diff
        pre = _base_ir()
        post = _add_circle(copy.deepcopy(pre), "2FF")
        self.diff = cad_diff.compute_diff(pre, post)

    def test_structural_required_keys(self):
        for k in ("schema", "diff_id", "before_ref", "after_ref",
                  "changed_handles", "summary", "diagnostics"):
            self.assertIn(k, self.diff, "diff missing required key %s" % k)
        for k in ("added", "removed", "modified"):
            self.assertIn(k, self.diff["summary"])
        self.assertIn("warnings", self.diff["diagnostics"])
        for side in ("before_ref", "after_ref"):
            self.assertEqual(self.diff[side]["kind"], "ir")
            self.assertIn("ref", self.diff[side])

    def test_validates_against_schema(self):
        jsonschema = _try_import_jsonschema()
        if jsonschema is None:
            self.skipTest("SKIPPED_DEP: jsonschema not importable")
        schema = _load_json(os.path.join(_SCHEMAS, "cad_diff.v1.schema.json"))
        jsonschema.Draft7Validator.check_schema(schema)
        validator = jsonschema.Draft7Validator(schema)
        errors = sorted(validator.iter_errors(self.diff), key=lambda e: list(e.path))
        self.assertEqual(
            errors, [],
            "cad_diff does not conform to cad_diff.v1: "
            + "; ".join("%s: %s" % ("/".join(str(p) for p in e.path), e.message)
                       for e in errors[:8]),
        )


if __name__ == "__main__":
    unittest.main()
