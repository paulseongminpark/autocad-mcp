#!/usr/bin/env python3
from __future__ import annotations

import json
import os
import unittest

from places import ROOT
_REPO = str(ROOT)

_SCHEMAS_DIR = os.path.join(_REPO, "schemas")
_JSON_ENCODING = "utf-8-sig"

_NEW_SCHEMA_FILES = (
    "cad_job.schema.json",
    "cad_result.v2.schema.json",
    "dwg_graph_ir.v1.schema.json",
    "cad_patch.v1.schema.json",
    "cad_diff.v1.schema.json",
    "validation_report.v1.schema.json",
    "visual_artifact.v1.schema.json",
)


def _load_json(path: str):
    with open(path, "r", encoding=_JSON_ENCODING) as fh:
        return json.load(fh)


def _try_import_jsonschema():
    try:
        import jsonschema
        return jsonschema
    except Exception:
        return None


class TestNewSchemasParse(unittest.TestCase):
    def test_all_new_schema_files_present_and_parse(self):
        for name in _NEW_SCHEMA_FILES:
            path = os.path.join(_SCHEMAS_DIR, name)
            with self.subTest(schema=name):
                self.assertTrue(os.path.isfile(path), "missing schema file: %s" % path)
                doc = _load_json(path)
                self.assertIsInstance(doc, dict, "%s is not a JSON object" % name)
                self.assertTrue(
                    doc.get("$id") or doc.get("$schema") or doc.get("type") or doc.get("$defs"),
                    "%s has no $id/$schema/type/$defs -- likely not a real schema" % name,
                )


class TestNewSchemasCheckSchema(unittest.TestCase):
    def setUp(self):
        self.jsonschema = _try_import_jsonschema()
        if self.jsonschema is None:
            self.skipTest("SKIPPED_DEP: jsonschema not importable")

    def test_each_schema_passes_check_schema(self):
        Draft7Validator = getattr(self.jsonschema, "Draft7Validator")
        for name in _NEW_SCHEMA_FILES:
            path = os.path.join(_SCHEMAS_DIR, name)
            with self.subTest(schema=name):
                doc = _load_json(path)
                try:
                    Draft7Validator.check_schema(doc)
                except self.jsonschema.exceptions.SchemaError as exc:
                    self.fail("%s failed check_schema: %s" % (name, exc))


class TestDwgGraphIrAcceptsFixture(unittest.TestCase):
    def test_make_fixture_ir_validates_against_schema(self):
        import ir_builder

        ir = ir_builder.make_fixture_ir()
        self.assertEqual(ir.get("schema"), "autocad_mcp.dwg_graph_ir.v1")
        self.assertIsInstance(ir.get("entities"), list)
        self.assertEqual(
            ir["diagnostics"]["entity_count"], len(ir["entities"]),
            "fixture IR violates its own truth gate (entity_count != len(entities))",
        )

        jsonschema = _try_import_jsonschema()
        if jsonschema is None:
            self.skipTest("SKIPPED_DEP: jsonschema not importable (structural checks ran)")

        schema = _load_json(os.path.join(_SCHEMAS_DIR, "dwg_graph_ir.v1.schema.json"))
        jsonschema.Draft7Validator.check_schema(schema)
        validator = jsonschema.Draft7Validator(schema)
        errors = sorted(validator.iter_errors(ir), key=lambda e: list(e.path))
        self.assertEqual(
            errors, [],
            "make_fixture_ir() does not conform to dwg_graph_ir.v1: "
            + "; ".join("%s: %s" % ("/".join(str(p) for p in e.path), e.message)
                       for e in errors[:10]),
        )

    def test_truth_gate_violation_is_caught_by_the_count_authority(self):
        import cadctl
        import ir_builder

        ir = ir_builder.make_fixture_ir()
        ir["entities"] = ir["entities"][:-1]
        self.assertNotEqual(
            ir["diagnostics"]["entity_count"], len(ir["entities"]),
            "setup error: corruption did not actually desync the count",
        )

        import tempfile
        with tempfile.TemporaryDirectory() as tmp:
            ir_path = os.path.join(tmp, "bad_ir.json")
            with open(ir_path, "w", encoding="utf-8") as fh:
                json.dump(ir, fh)
            report = cadctl.Cad().validate(ir_path)["report"]
        gate = next(g for g in report["gates"] if g["id"] == "entity_count_consistency")
        self.assertEqual(gate["status"], "fail",
                         "the count-consistency gate did NOT fail on a desynced IR")
        self.assertEqual(report["status"], "fail",
                         "overall verdict not 'fail' despite the required gate failing")

    def test_structural_fallback_catches_count_desync_without_jsonschema(self):
        import ir_builder

        ir = ir_builder.make_fixture_ir()
        ir["entities"] = ir["entities"][:-1]

        if _try_import_jsonschema() is not None:
            import builtins
            real_import = builtins.__import__

            def _no_jsonschema(name, *a, **k):
                if name == "jsonschema":
                    raise ImportError("hidden for structural-fallback test")
                return real_import(name, *a, **k)

            builtins.__import__ = _no_jsonschema
            try:
                ok, method, errs = ir_builder._validate_ir(ir)
            finally:
                builtins.__import__ = real_import
        else:
            ok, method, errs = ir_builder._validate_ir(ir)

        self.assertEqual(method, "structural",
                         "expected the structural fallback path")
        self.assertFalse(ok, "structural fallback accepted a desynced IR")
        self.assertTrue(
            any("truth gate" in e.lower() or "entity_count" in e for e in errs),
            "structural fallback did not surface the count desync; errors=%r" % errs,
        )


if __name__ == "__main__":
    unittest.main()
