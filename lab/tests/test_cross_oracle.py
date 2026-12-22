#!/usr/bin/env python3
from __future__ import annotations

import json
import os
import tempfile
import unittest

from places import ROOT
_REPO = str(ROOT)

import cross_oracle


def _line_entity(handle, layer="0", start=(0.0, 0.0, 0.0), end=(10.0, 0.0, 0.0)):
    return {
        "handle": handle, "class": "AcDbLine", "dxf_name": "LINE",
        "owner_handle": "1F", "space": "model", "layer": layer,
        "bbox": [start[0], start[1], start[2], end[0], end[1], end[2]],
        "geometry": {"kind": "line", "start": list(start), "end": list(end)},
    }


def _ir(*entities):
    return {"schema": cross_oracle.IR_SCHEMA_ID, "entities": list(entities)}


class TestCompareMultisetMandatedScenarios(unittest.TestCase):
    def test_agree_returns_ok(self):
        oracle = _ir(_line_entity("2A7"))
        native = _ir(_line_entity("2A7"))
        result = cross_oracle.compare_multiset(oracle, native)
        self.assertEqual(result["status"], cross_oracle.STATUS_OK)
        self.assertEqual(result["exit_code"], cross_oracle.EXIT_OK)
        self.assertEqual(result["tripwires"], [])
        self.assertEqual(result["disagreements"], [])
        self.assertEqual(result["not_certified_fields"], [])

    def test_one_field_multiset_drift_returns_disagreement(self):
        oracle = _ir(_line_entity("2A7", layer="1"))
        native = _ir(_line_entity("2A7", layer="0"))
        result = cross_oracle.compare_multiset(oracle, native)
        self.assertEqual(result["status"], cross_oracle.STATUS_DISAGREEMENT)
        self.assertEqual(result["exit_code"], cross_oracle.EXIT_DISAGREEMENT)
        self.assertEqual(result["tripwires"], [])
        fields = {d["field"] for d in result["disagreements"]}
        self.assertIn("layer", fields)
        layer_diff = next(d for d in result["disagreements"] if d["field"] == "layer")
        values = {vd["value"] for vd in layer_diff["value_diffs"]}
        self.assertEqual(values, {"1", "0"})

    def test_oracle_populated_native_null_is_tripwire(self):
        oracle = _ir(_line_entity("2A7", layer="0"))
        native_entity = _line_entity("2A7", layer="0")
        del native_entity["layer"]
        native = _ir(native_entity)
        result = cross_oracle.compare_multiset(oracle, native)
        self.assertEqual(result["status"], cross_oracle.STATUS_TRIPWIRE)
        self.assertEqual(result["exit_code"], cross_oracle.EXIT_TRIPWIRE)
        self.assertEqual(result["disagreements"], [])
        self.assertEqual(len(result["tripwires"]), 1)
        tw = result["tripwires"][0]
        self.assertEqual(tw["field"], "layer")
        self.assertEqual(tw["oracle_populated_count"], 1)
        self.assertEqual(tw["native_populated_count"], 0)

    def test_unsupported_oracle_field_is_not_certified(self):
        oracle_entity = _line_entity("2A7")
        oracle_entity["unsupported_field"] = "extra"
        oracle = _ir(oracle_entity)
        native = _ir(_line_entity("2A7"))
        result = cross_oracle.compare_multiset(oracle, native)
        self.assertEqual(result["status"], cross_oracle.STATUS_NOT_CERTIFIED)
        self.assertEqual(result["exit_code"], cross_oracle.EXIT_NOT_CERTIFIED)
        self.assertEqual(result["tripwires"], [])
        self.assertEqual(result["disagreements"], [])
        self.assertEqual(len(result["not_certified_fields"]), 1)
        self.assertEqual(result["not_certified_fields"][0]["field"], "unsupported_field")
        self.assertEqual(result["not_certified_fields"][0]["handle"], "2A7")


class TestCompareMultisetRigor(unittest.TestCase):
    def test_multiset_is_order_independent_across_multiple_entities(self):
        oracle = _ir(_line_entity("A1", layer="0"), _line_entity("A2", layer="1"))
        native_reversed = _ir(_line_entity("A2", layer="1"), _line_entity("A1", layer="0"))
        result = cross_oracle.compare_multiset(oracle, native_reversed)
        self.assertEqual(result["status"], cross_oracle.STATUS_OK)

    def test_multiset_catches_distribution_mismatch_with_equal_totals(self):
        oracle = _ir(_line_entity("A1", layer="0"), _line_entity("A2", layer="1"))
        native_skewed = _ir(_line_entity("A1", layer="0"), _line_entity("A2", layer="0"))
        result = cross_oracle.compare_multiset(oracle, native_skewed)
        self.assertEqual(result["status"], cross_oracle.STATUS_DISAGREEMENT)
        self.assertEqual(result["exit_code"], cross_oracle.EXIT_DISAGREEMENT)

    def test_tripwire_outranks_disagreement_found_on_a_different_field(self):
        oracle = _ir(_line_entity("A1", layer="0", end=(10.0, 0.0, 0.0)))
        native_entity = _line_entity("A1", layer="0", end=(99.0, 0.0, 0.0))
        del native_entity["layer"]
        native = _ir(native_entity)
        result = cross_oracle.compare_multiset(oracle, native)
        self.assertEqual(result["status"], cross_oracle.STATUS_TRIPWIRE)
        self.assertEqual(result["exit_code"], cross_oracle.EXIT_TRIPWIRE)
        self.assertEqual(result["summary"]["tripwire_count"], 1)
        self.assertGreaterEqual(result["summary"]["disagreement_count"], 1)

    def test_geometry_tolerance_absorbs_roundoff_but_not_a_real_shift(self):
        oracle = _ir(_line_entity("A1", end=(10.0, 0.0, 0.0)))
        native_noise = _ir(_line_entity("A1", end=(10.0 + 1e-9, 0.0, 0.0)))
        ok = cross_oracle.compare_multiset(oracle, native_noise)
        self.assertEqual(ok["status"], cross_oracle.STATUS_OK)

        native_shifted = _ir(_line_entity("A1", end=(10.5, 0.0, 0.0)))
        bad = cross_oracle.compare_multiset(oracle, native_shifted)
        self.assertEqual(bad["status"], cross_oracle.STATUS_DISAGREEMENT)

        exact = cross_oracle.compare_multiset(oracle, native_noise, geometry_tolerance=0)
        self.assertEqual(exact["status"], cross_oracle.STATUS_DISAGREEMENT)

    def test_supported_fields_override_widens_active_comparison(self):
        oracle_entity = _line_entity("A1")
        oracle_entity["linetype"] = "DASHED"
        native_entity = _line_entity("A1")
        native_entity["linetype"] = "CONTINUOUS"
        oracle, native = _ir(oracle_entity), _ir(native_entity)

        default_result = cross_oracle.compare_multiset(oracle, native)
        self.assertEqual(default_result["status"], cross_oracle.STATUS_NOT_CERTIFIED)
        self.assertEqual(default_result["exit_code"], cross_oracle.EXIT_NOT_CERTIFIED)
        self.assertEqual(default_result["disagreements"], [])
        not_certified_fields = {f["field"] for f in default_result["not_certified_fields"]}
        self.assertIn("linetype", not_certified_fields)

        widened = cross_oracle.compare_multiset(
            oracle, native,
            supported_fields={"LINE": {"top": ["layer", "bbox", "linetype"]}})
        self.assertEqual(widened["status"], cross_oracle.STATUS_DISAGREEMENT)
        fields = {d["field"] for d in widened["disagreements"]}
        self.assertIn("linetype", fields)
        self.assertEqual(widened["not_certified_fields"], [])

    def test_certified_fields_for_kind_is_deterministic_and_ordered(self):
        first = cross_oracle.certified_fields_for_kind("LINE")
        second = cross_oracle.certified_fields_for_kind("LINE")
        self.assertEqual(first, second)
        self.assertIn("layer", first)
        self.assertIn("bbox", first)
        self.assertIn("geometry.start", first)


class TestFindUncertifiedOracleFields(unittest.TestCase):
    def test_flags_unknown_top_level_and_geometry_leaf_independently(self):
        ent = _line_entity("A1")
        ent["totally_made_up"] = 1
        ent["geometry"]["also_made_up"] = 2
        findings = cross_oracle.find_uncertified_oracle_fields(_ir(ent))
        fields = {f["field"] for f in findings}
        self.assertEqual(fields, {"totally_made_up", "geometry.also_made_up"})

    def test_recognized_schema_fields_never_flagged(self):
        ent = _line_entity("A1")
        ent["class"] = "AcDbLine"
        ent["owner_handle"] = "1F"
        ent["space"] = "model"
        findings = cross_oracle.find_uncertified_oracle_fields(_ir(ent))
        self.assertEqual(findings, [])

    def test_recognized_but_uncompared_data_field_flagged_when_populated(self):
        ent = _line_entity("A1")
        ent["linetype"] = "DASHED"
        ent["visible"] = True
        findings = cross_oracle.find_uncertified_oracle_fields(_ir(ent))
        fields = {f["field"] for f in findings}
        self.assertEqual(fields, {"linetype", "visible"})

    def test_identity_and_provenance_fields_remain_exempt_even_when_uncompared(self):
        ent = _line_entity("A1")
        ent["source"] = {"extractor": "oracle"}
        findings = cross_oracle.find_uncertified_oracle_fields(_ir(ent))
        self.assertEqual(findings, [])


class TestKnownFieldRegistryMatchesSchema(unittest.TestCase):
    def test_known_entity_and_geometry_fields_match_the_json_schema(self):
        schema_path = os.path.join(_REPO, "schemas", "dwg_graph_ir.v1.schema.json")
        with open(schema_path, "r", encoding="utf-8-sig") as fh:
            schema = json.load(fh)
        defs = schema["$defs"]
        entity_fields = frozenset(defs["entity"]["properties"].keys())
        geometry_fields = frozenset(defs["geometry"]["properties"].keys())
        self.assertEqual(cross_oracle._KNOWN_ENTITY_FIELDS, entity_fields)
        self.assertEqual(cross_oracle._KNOWN_GEOMETRY_LEAF_FIELDS, geometry_fields)


class TestRunLiveCrossOracle(unittest.TestCase):
    def test_unknown_engine_is_reported_unavailable(self):
        result = cross_oracle.run_live_cross_oracle("staged.dwg", _ir(), engine="bogus")
        self.assertEqual(result["status"], cross_oracle.STATUS_UNAVAILABLE)
        self.assertEqual(result["exit_code"], cross_oracle.EXIT_UNAVAILABLE)

    def test_router_process_error_is_reported_truthfully_not_faked_ok(self):
        def fake_router_extract(staged, run_dir, *, intent):
            return {"command": None, "exit_code": None,
                    "error": "router entrypoint missing: tools/autocad-router.ps1",
                    "envelope": None}

        def fail_ir_from_extract(extract, summary, source_meta):
            self.fail("ir_from_extract must not be called when the router process itself errored")

        result = cross_oracle.run_live_cross_oracle(
            "staged.dwg", _ir(), engine="accoreconsole",
            router_extract=fake_router_extract, ir_from_extract=fail_ir_from_extract)
        self.assertEqual(result["status"], cross_oracle.STATUS_UNAVAILABLE)
        self.assertEqual(result["exit_code"], cross_oracle.EXIT_UNAVAILABLE)
        self.assertIn("router entrypoint missing", result["reason"])

    def test_router_non_pass_status_is_reported_truthfully_not_faked_ok(self):
        def fake_router_extract(staged, run_dir, *, intent):
            return {"command": ["powershell"], "exit_code": 1, "error": None,
                    "envelope": {"status": "UNAVAILABLE", "selection": {"available": False}}}

        def fail_ir_from_extract(extract, summary, source_meta):
            self.fail("ir_from_extract must not be called when the router did not PASS")

        result = cross_oracle.run_live_cross_oracle(
            "staged.dwg", _ir(), engine="accoreconsole",
            router_extract=fake_router_extract, ir_from_extract=fail_ir_from_extract)
        self.assertEqual(result["status"], cross_oracle.STATUS_UNAVAILABLE)
        self.assertEqual(result["router_status"], "UNAVAILABLE")

    def test_router_pass_without_extract_json_is_reported_truthfully(self):
        def fake_router_extract(staged, run_dir, *, intent):
            self.assertEqual(intent, "dxf")
            return {"command": ["powershell"], "exit_code": 0, "error": None,
                    "envelope": {"status": "PASS",
                                 "execution": {"engine_exit_code": 0,
                                               "engine_output": {"status": "ok",
                                                                  "entity_count": 3}}}}

        def fail_ir_from_extract(extract, summary, source_meta):
            self.fail("ir_from_extract must not be called without a per-entity extract_json")

        result = cross_oracle.run_live_cross_oracle(
            "staged.dwg", _ir(), engine="ezdxf",
            router_extract=fake_router_extract, ir_from_extract=fail_ir_from_extract)
        self.assertEqual(result["status"], cross_oracle.STATUS_UNAVAILABLE)
        self.assertEqual(result["exit_code"], cross_oracle.EXIT_UNAVAILABLE)
        self.assertIn("extract_json", result["reason"])

    def test_end_to_end_with_injected_router_and_real_ir_builder_agrees(self):
        import ir_builder

        extract = {
            "schema": "autocad_mcp.dwg_geometry_extract.v1", "route": "dwg_truth_autocad",
            "status": "ok", "source": {"dwg_name": "staged.dwg", "format": "dwg"},
            "summary": {"modelspace_count": 1, "entities_by_type": {"LINE": 1}},
            "entities": [{
                "handle": "2A7", "object_id": "id-1", "type": "LINE", "layer": "0",
                "geometry": {
                    "kind": "line",
                    "start": {"x": 0.0, "y": 0.0, "z": 0.0},
                    "end": {"x": 10.0, "y": 0.0, "z": 0.0},
                },
            }],
        }

        with tempfile.TemporaryDirectory() as td:
            extract_path = os.path.join(td, "extract_arx.json")
            with open(extract_path, "w", encoding="utf-8") as fh:
                json.dump(extract, fh)

            def fake_router_extract(staged, run_dir, *, intent):
                self.assertEqual(intent, "dwg")
                self.assertEqual(staged, "staged.dwg")
                return {"command": ["powershell", "-File", "autocad-router.ps1"],
                        "exit_code": 0, "error": None,
                        "envelope": {"status": "PASS",
                                     "execution": {"engine_exit_code": 0,
                                                   "engine_output": {
                                                       "status": "ok",
                                                       "winning_engine": "arx",
                                                       "extract_json": extract_path,
                                                   }}}}

            native_ir = ir_builder.build_ir_from_extract(
                extract, extract["summary"],
                {"extractor": "native_fixture", "engine_tier": "native_arx",
                 "route": "dwg_truth_autocad", "dwg_path": "staged.dwg", "byte_size": 0})

            result = cross_oracle.run_live_cross_oracle(
                "staged.dwg", native_ir, engine="accoreconsole",
                router_extract=fake_router_extract,
                ir_from_extract=ir_builder.build_ir_from_extract)

        self.assertEqual(result["status"], cross_oracle.STATUS_OK)
        self.assertEqual(result["exit_code"], cross_oracle.EXIT_OK)
        self.assertEqual(result["engine"], "accoreconsole")
        self.assertEqual(result["intent"], "dwg")


class TestCli(unittest.TestCase):
    def test_main_compares_two_ir_files_and_writes_out(self):
        with tempfile.TemporaryDirectory() as td:
            oracle_path = os.path.join(td, "oracle.json")
            native_path = os.path.join(td, "native.json")
            out_path = os.path.join(td, "out.json")
            with open(oracle_path, "w", encoding="utf-8") as fh:
                json.dump(_ir(_line_entity("2A7", layer="1")), fh)
            with open(native_path, "w", encoding="utf-8") as fh:
                json.dump(_ir(_line_entity("2A7", layer="0")), fh)

            code = cross_oracle.main(["--oracle-ir", oracle_path, "--native-ir", native_path,
                                      "--out", out_path])

            self.assertEqual(code, cross_oracle.EXIT_DISAGREEMENT)
            self.assertTrue(os.path.exists(out_path))
            with open(out_path, "r", encoding="utf-8") as fh:
                written = json.load(fh)
            self.assertEqual(written["status"], cross_oracle.STATUS_DISAGREEMENT)

    def test_main_staged_dwg_requires_native_ir(self):
        self.assertEqual(cross_oracle.main(["--staged-dwg", "some.dwg"]), 2)

    def test_main_oracle_ir_alone_is_blocked(self):
        self.assertEqual(cross_oracle.main(["--oracle-ir", "a.json"]), 2)

    def test_selftest_passes(self):
        self.assertEqual(cross_oracle._selftest(), 0)


if __name__ == "__main__":
    unittest.main()
