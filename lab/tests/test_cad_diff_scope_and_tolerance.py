#!/usr/bin/env python3
from __future__ import annotations

import copy
import json
import math
import os
import unittest

from places import LAB, ROOT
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


def _relabel_handles(ir, prefix):
    out = copy.deepcopy(ir)
    for i, e in enumerate(out["entities"]):
        e["handle"] = "%s%d" % (prefix, i)
    return out


def _insert_entity(handle, position, rotation, layer="0"):
    return {
        "handle": handle, "class": "AcDbBlockReference", "dxf_name": "INSERT",
        "owner_handle": "1", "space": "model", "layer": layer,
        "bbox": [position[0] - 1, position[1] - 1, 0.0,
                 position[0] + 1, position[1] + 1, 0.0],
        "geometry": {"kind": "block_reference", "position": list(position),
                     "rotation": rotation, "block_name": "X"},
        "source": {"extractor": "test", "decoded": True},
    }


def _ir(entities):
    return {
        "schema": "autocad_mcp.dwg_graph_ir.v1",
        "entities": entities,
        "diagnostics": {"entity_count": len(entities)},
    }


class TestDiffIdBasisDistinct(unittest.TestCase):
    def test_diff_id_basis_distinct(self):
        import cad_diff
        pre = _base_ir()
        post = copy.deepcopy(pre)
        d_handle = cad_diff.compute_diff(pre, post, comparison_basis="handle")
        d_geometry = cad_diff.compute_diff(pre, post, comparison_basis="geometry")
        self.assertEqual(d_handle["diagnostics"]["comparison_basis"], "handle")
        self.assertEqual(d_geometry["diagnostics"]["comparison_basis"], "geometry")
        self.assertNotEqual(d_handle["diff_id"], d_geometry["diff_id"])


class TestDiffIdGeometryReproducible(unittest.TestCase):
    def test_diff_id_geometry_reproducible(self):
        import cad_diff
        source = _base_ir()
        regen_a = _relabel_handles(source, "A")
        regen_b = _relabel_handles(source, "B")
        self.assertNotEqual(
            [e["handle"] for e in regen_a["entities"]],
            [e["handle"] for e in regen_b["entities"]],
            "test fixture bug: the two regen runs must actually use different handles",
        )

        diff_a = cad_diff.compute_diff(source, regen_a, comparison_basis="geometry")
        diff_b = cad_diff.compute_diff(source, regen_b, comparison_basis="geometry")

        self.assertEqual(diff_a["summary"]["modified"], 0)
        self.assertEqual(diff_a["summary"]["added"], 0)
        self.assertEqual(diff_a["summary"]["removed"], 0)
        self.assertEqual(diff_a["diff_id"], diff_b["diff_id"])

    def test_handle_basis_unaffected_by_regen_fix(self):
        import cad_diff
        source = _base_ir()
        regen_a = _relabel_handles(source, "A")
        regen_b = _relabel_handles(source, "B")

        diff_a = cad_diff.compute_diff(source, regen_a, comparison_basis="handle")
        diff_b = cad_diff.compute_diff(source, regen_b, comparison_basis="handle")
        self.assertNotEqual(diff_a["diff_id"], diff_b["diff_id"])
        diff_a2 = cad_diff.compute_diff(source, regen_a, comparison_basis="handle")
        self.assertEqual(
            json.dumps(diff_a, sort_keys=True, ensure_ascii=False),
            json.dumps(diff_a2, sort_keys=True, ensure_ascii=False),
        )


class TestPerQuantityToleranceBoundary(unittest.TestCase):
    def test_bucket_edge_within_tolerance_not_false_fail(self):
        import cad_diff
        tol = cad_diff.DEFAULT_GEOMETRY_TOLERANCE
        v1 = 5.0
        v2 = 5.0 - 0.4 * tol
        self.assertLess(abs(v1 - v2), tol)
        self.assertNotEqual(math.floor(v1 / tol), math.floor(v2 / tol))

        pre = _ir([_insert_entity("AAA", (v1, 0.0, 0.0), 0.0)])
        post = _ir([_insert_entity("ZZZ", (v2, 0.0, 0.0), 0.0)])
        diff = cad_diff.compute_diff(pre, post, comparison_basis="geometry")
        self.assertEqual(diff["summary"]["modified"], 0)
        self.assertEqual(diff["summary"]["added"], 0)
        self.assertEqual(diff["summary"]["removed"], 0)
        self.assertEqual(diff["summary"]["unchanged"], 1)

    def test_large_coordinate_angle_error_not_false_pass(self):
        import cad_diff
        large = 2.0e7
        angle_delta = 1e-6
        profile = cad_diff.default_tolerance_profile()
        self.assertGreater(angle_delta, profile["angle"],
                           "fixture bug: angle_delta must exceed the real angle tolerance")
        leaked_tolerance = cad_diff._effective_tolerance("length", large, profile)
        self.assertLess(angle_delta, leaked_tolerance,
                        "fixture bug: angle_delta must be a false-pass risk under kind leakage")

        pre = _ir([_insert_entity("AAA", (large, 0.0, 0.0), 0.0)])
        post = _ir([_insert_entity("ZZZ", (large, 0.0, 0.0), angle_delta)])
        diff = cad_diff.compute_diff(pre, post, comparison_basis="geometry")
        self.assertEqual(diff["summary"]["modified"], 1,
                         "false-PASS: a real angular error was swallowed by large-coordinate scaling")
        self.assertEqual(diff["summary"]["unchanged"], 0)

    def test_large_coordinate_length_noise_not_false_fail(self):
        import cad_diff
        large = 2.0e7
        noise = 0.005
        profile = cad_diff.default_tolerance_profile()
        scaled_tol = cad_diff._effective_tolerance("length", large, profile)
        self.assertGreater(noise, profile["length"])
        self.assertLess(noise, scaled_tol)

        pre = _ir([_insert_entity("AAA", (large, 0.0, 0.0), 0.0)])
        post = _ir([_insert_entity("ZZZ", (large + noise, 0.0, 0.0), 0.0)])
        diff = cad_diff.compute_diff(pre, post, comparison_basis="geometry")
        self.assertEqual(diff["summary"]["modified"], 0,
                         "false-FAIL: proportional noise on a large coordinate was flagged as a change")
        self.assertEqual(diff["summary"]["unchanged"], 1)


class TestLargeCoordinateFalsePass(unittest.TestCase):
    def test_2e7_vs_3e7_reported_modified(self):
        import cad_diff
        pre = _ir([_insert_entity("AAA", (2.0e7, 0.0, 0.0), 0.0)])
        post = _ir([_insert_entity("ZZZ", (3.0e7, 0.0, 0.0), 0.0)])
        diff = cad_diff.compute_diff(pre, post, comparison_basis="geometry")
        self.assertEqual(diff["summary"]["modified"], 1,
                         "false-PASS: two genuinely different large coordinates "
                         "(2e7 vs 3e7) collapsed onto the same fingerprint bucket")
        self.assertEqual(diff["summary"]["unchanged"], 0)
        self.assertEqual(diff["summary"]["added"], 0)
        self.assertEqual(diff["summary"]["removed"], 0)

    def test_other_large_coordinate_pair_also_detected(self):
        import cad_diff
        pre = _ir([_insert_entity("AAA", (5.0e7, 0.0, 0.0), 0.0)])
        post = _ir([_insert_entity("ZZZ", (8.0e7, 0.0, 0.0), 0.0)])
        diff = cad_diff.compute_diff(pre, post, comparison_basis="geometry")
        self.assertEqual(diff["summary"]["modified"], 1)
        self.assertEqual(diff["summary"]["unchanged"], 0)


class TestHalfBucketBoundaryPairwise(unittest.TestCase):
    def test_half_bucket_straddle_within_tolerance_is_equal(self):
        import cad_diff
        tol = cad_diff.DEFAULT_GEOMETRY_TOLERANCE
        n = 5_000_000
        a = (n - 0.5 - 0.2) * tol
        b = (n - 0.5 + 0.2) * tol
        self.assertLess(abs(a - b), tol)
        self.assertAlmostEqual(abs(a - b), 0.4 * tol, places=12)
        self.assertNotEqual(
            round(a / tol), round(b / tol),
            "fixture bug: a and b must actually straddle a round()-bucket "
            "boundary to exercise the half-bucket defect")

        pre = _ir([_insert_entity("AAA", (a, 0.0, 0.0), 0.0)])
        post = _ir([_insert_entity("ZZZ", (b, 0.0, 0.0), 0.0)])
        diff = cad_diff.compute_diff(pre, post, comparison_basis="geometry")
        self.assertEqual(diff["summary"]["modified"], 0,
                         "false-FAIL: two values only 0.4*tol apart (well within "
                         "tolerance) were reported as changed because they "
                         "straddled a rounding-grid boundary")
        self.assertEqual(diff["summary"]["unchanged"], 1)

    def test_values_two_tol_apart_are_reported_modified(self):
        import cad_diff
        tol = cad_diff.DEFAULT_GEOMETRY_TOLERANCE
        v1 = 5.0
        v2 = 5.0 + 2 * tol
        pre = _ir([_insert_entity("AAA", (v1, 0.0, 0.0), 0.0)])
        post = _ir([_insert_entity("ZZZ", (v2, 0.0, 0.0), 0.0)])
        diff = cad_diff.compute_diff(pre, post, comparison_basis="geometry")
        self.assertEqual(diff["summary"]["modified"], 1)
        self.assertEqual(diff["summary"]["unchanged"], 0)


def _ratio_entity(handle, key, value, layer="0"):
    return {
        "handle": handle, "class": "AcDbEntity", "dxf_name": "TESTENT",
        "owner_handle": "1", "space": "model", "layer": layer,
        "bbox": [], "geometry": {"kind": "ratio_test", key: value},
        "source": {"extractor": "test", "decoded": True},
    }


class TestScaleRatioToleranceClassification(unittest.TestCase):
    def test_keys_classified_as_scale_kind(self):
        import cad_diff
        for key in ("scale", "bulge", "minor_ratio"):
            self.assertEqual(cad_diff._quantity_kind(key), "scale", key)

    def test_ratio_edit_between_scale_and_length_tolerance_is_modified(self):
        import cad_diff
        profile = cad_diff.default_tolerance_profile()
        delta = 3e-7
        self.assertGreater(delta, profile["scale"])
        self.assertLess(delta, profile["length"])
        for key in ("scale", "bulge", "minor_ratio"):
            pre = _ir([_ratio_entity("AAA", key, 1.0)])
            post = _ir([_ratio_entity("ZZZ", key, 1.0 + delta)])
            diff = cad_diff.compute_diff(pre, post, comparison_basis="geometry")
            self.assertEqual(diff["summary"]["modified"], 1,
                             "false-PASS: a %r delta of %.1e was swallowed by a "
                             "looser tolerance kind" % (key, delta))
            self.assertEqual(diff["summary"]["unchanged"], 0, key)

    def test_ratio_noise_within_scale_tolerance_is_unchanged(self):
        import cad_diff
        profile = cad_diff.default_tolerance_profile()
        noise = profile["scale"] * 0.1
        for key in ("scale", "bulge", "minor_ratio"):
            pre = _ir([_ratio_entity("AAA", key, 1.0)])
            post = _ir([_ratio_entity("ZZZ", key, 1.0 + noise)])
            diff = cad_diff.compute_diff(pre, post, comparison_basis="geometry")
            self.assertEqual(diff["summary"]["modified"], 0, key)
            self.assertEqual(diff["summary"]["unchanged"], 1, key)


class TestDiffScopeLegislation(unittest.TestCase):
    def test_identical_irs_zero_diff_both_scopes(self):
        pre = _base_ir()
        pre["entities"].append(_insert_entity("P01", (0.0, 0.0, 0.0), 0.0))
        pre["entities"][-1]["space"] = "paper"
        post = copy.deepcopy(pre)

        import cad_diff
        for scope in (cad_diff.MODELSPACE_ENTITIES_ONLY, cad_diff.FULL_DATABASE):
            diff = cad_diff.compute_diff(pre, post, diff_scope=scope)
            self.assertEqual(diff["summary"]["added"], 0, scope)
            self.assertEqual(diff["summary"]["removed"], 0, scope)
            self.assertEqual(diff["summary"]["modified"], 0, scope)
            self.assertEqual(diff["diagnostics"]["diff_scope"], scope)

    def test_modelspace_scope_excludes_non_model_space_entities(self):
        import cad_diff
        pre = _base_ir()
        post_new_paper_entity = copy.deepcopy(pre)
        paper_ent = _insert_entity("P02", (0.0, 0.0, 0.0), 0.0)
        paper_ent["space"] = "paper"
        post_new_paper_entity["entities"].append(paper_ent)

        d_modelspace = cad_diff.compute_diff(
            pre, post_new_paper_entity, diff_scope=cad_diff.MODELSPACE_ENTITIES_ONLY)
        d_full = cad_diff.compute_diff(
            pre, post_new_paper_entity, diff_scope=cad_diff.FULL_DATABASE)

        self.assertEqual(d_modelspace["summary"]["added"], 0,
                         "a new paperspace entity leaked into modelspace_entities_only")
        self.assertEqual(d_full["summary"]["added"], 1,
                         "full_database must see the new paperspace entity")

    def test_default_scope_is_modelspace_entities_only(self):
        import cad_diff
        pre = _base_ir()
        diff = cad_diff.compute_diff(pre, copy.deepcopy(pre))
        self.assertEqual(diff["diagnostics"]["diff_scope"], cad_diff.MODELSPACE_ENTITIES_ONLY)

    def test_invalid_diff_scope_raises(self):
        import cad_diff
        pre = _base_ir()
        with self.assertRaises(ValueError):
            cad_diff.compute_diff(pre, copy.deepcopy(pre), diff_scope="not_a_real_scope")


class TestSeedBaselineMask(unittest.TestCase):
    def test_full_database_mask_excludes_reissued_seed_record(self):
        import cad_diff
        pre = _base_ir()
        seed_record = {
            "handle": "SEED1", "class": "AcDbLayerTableRecord", "dxf_name": "LAYER_DEF",
            "owner_handle": "", "space": "model", "layer": "0", "bbox": [],
            "geometry": {"kind": "unsupported"},
            "source": {"extractor": "test", "decoded": False},
        }
        pre["entities"].append(seed_record)
        post = copy.deepcopy(pre)
        for e in post["entities"]:
            if e["handle"] == "SEED1":
                e["handle"] = "SEED1-REGEN"
        post["entities"].append(_insert_entity("NEW1", (5.0, 5.0, 0.0), 0.0))

        mask = [{"dxf_name": "LAYER_DEF", "layer": "0"}]

        d_nomask = cad_diff.compute_diff(pre, post, diff_scope=cad_diff.FULL_DATABASE)
        nomask_handles = {r["handle"] for r in d_nomask["changed_handles"]}
        self.assertIn("SEED1", nomask_handles)
        self.assertIn("SEED1-REGEN", nomask_handles)

        d_masked = cad_diff.compute_diff(pre, post, diff_scope=cad_diff.FULL_DATABASE,
                                         seed_baseline_mask=mask)
        masked_handles = {r["handle"] for r in d_masked["changed_handles"]}
        self.assertNotIn("SEED1", masked_handles)
        self.assertNotIn("SEED1-REGEN", masked_handles)
        by_handle_change = {(r["handle"], r["change"]) for r in d_masked["changed_handles"]}
        self.assertIn(("NEW1", "added"), by_handle_change)
        self.assertGreaterEqual(d_masked["diagnostics"]["seed_baseline_excluded_before"], 1)
        self.assertGreaterEqual(d_masked["diagnostics"]["seed_baseline_excluded_after"], 1)

    def test_mask_ignored_under_modelspace_scope(self):
        import cad_diff
        pre = _base_ir()
        post = copy.deepcopy(pre)
        mask = [{"dxf_name": "LINE", "layer": "0"}]
        diff = cad_diff.compute_diff(pre, post, diff_scope=cad_diff.MODELSPACE_ENTITIES_ONLY,
                                     seed_baseline_mask=mask)
        self.assertNotIn("seed_baseline_excluded_before", diff["diagnostics"])
        self.assertEqual(diff["summary"]["unchanged"], len(pre["entities"]))


class TestDiffScopeConfigShape(unittest.TestCase):
    def test_config_file_shape(self):
        cfg = _load_json(os.path.join(LAB, "config", "diff_scope.json"))
        self.assertEqual(cfg.get("default_scope"), "modelspace_entities_only")
        self.assertEqual(cfg.get("freeze_scope"), "full_database")
        self.assertIn("modelspace_entities_only", cfg.get("scopes", {}))
        self.assertIn("full_database", cfg.get("scopes", {}))
        self.assertEqual(
            sorted(cfg.get("valid_scopes", [])),
            ["full_database", "modelspace_entities_only"],
        )

    def test_load_diff_scope_config_matches_file(self):
        import cad_diff
        cfg = cad_diff.load_diff_scope_config()
        on_disk = _load_json(os.path.join(LAB, "config", "diff_scope.json"))
        self.assertEqual(cfg.get("default_scope"), on_disk.get("default_scope"))
        self.assertEqual(cfg.get("freeze_scope"), on_disk.get("freeze_scope"))


class TestFullDatabaseDiffSchemaConforms(unittest.TestCase):
    def test_validates_against_schema(self):
        jsonschema = _try_import_jsonschema()
        if jsonschema is None:
            self.skipTest("SKIPPED_DEP: jsonschema not importable")
        import cad_diff
        pre = _base_ir()
        post = _relabel_handles(pre, "R")
        diff = cad_diff.compute_diff(pre, post, comparison_basis="geometry",
                                     diff_scope=cad_diff.FULL_DATABASE)
        schema = _load_json(os.path.join(_SCHEMAS, "cad_diff.v1.schema.json"))
        jsonschema.Draft7Validator.check_schema(schema)
        validator = jsonschema.Draft7Validator(schema)
        errors = sorted(validator.iter_errors(diff), key=lambda e: list(e.path))
        self.assertEqual(
            errors, [],
            "full_database geometry-basis diff does not conform to cad_diff.v1: "
            + "; ".join("%s: %s" % ("/".join(str(p) for p in e.path), e.message)
                       for e in errors[:8]),
        )


if __name__ == "__main__":
    unittest.main()
