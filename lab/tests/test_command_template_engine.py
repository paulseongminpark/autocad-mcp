"""Governed command template rules: registry load + write-mode-enum guard, slot
validation (enum/int_range/float_range/name_token/staged_path), the universal
hostile-character injection gate, and render_script determinism +
undeclared/unknown-arg rejection.
"""
import json
import tempfile
import unittest
from pathlib import Path

from places import ROOT

import command_template_engine as cte


# --------------------------------------------------------------------------- #
# Registry load
# --------------------------------------------------------------------------- #
class TestLoadTemplates(unittest.TestCase):
    def test_real_registry_loads_and_has_both_templates(self):
        templates = cte.load_templates()
        self.assertIn("maintenance.drawing.audit", templates)
        self.assertIn("maintenance.drawing.purge", templates)

    def _folder(self, **templates):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        for name, template in templates.items():
            (Path(tmp.name) / f"{name}.json").write_text(json.dumps(template), encoding="utf-8")
        return tmp.name

    def test_rejects_write_original_in_allowed_list(self):
        folder = self._folder(evil={
            "template_id": "evil",
            "write_mode": {"default": "write_original", "allowed": ["write_original"]},
            "command_sequence": [{"literal": "QUIT"}],
            "slots": {},
        })
        with self.assertRaises(cte.TemplateError) as ctx:
            cte.load_templates(folder)
        self.assertEqual(ctx.exception.code, "INVALID_TEMPLATE_REGISTRY")

    def test_every_file_of_the_folder_is_a_template(self):
        read = {"default": "read", "allowed": ["read"]}
        folder = self._folder(one={"template_id": "one", "write_mode": read}, two={"template_id": "two", "write_mode": read})
        self.assertEqual(set(cte.load_templates(folder)), {"one", "two"})

    def test_a_file_named_unlike_its_template_is_refused(self):
        folder = self._folder(one={"template_id": "two", "write_mode": {"allowed": ["read"]}})
        with self.assertRaises(cte.TemplateError) as ctx:
            cte.load_templates(folder)
        self.assertEqual(ctx.exception.code, "INVALID_TEMPLATE_REGISTRY")

    def test_real_registry_templates_never_allow_write_original(self):
        templates = cte.load_templates()
        for tid, t in templates.items():
            allowed = t.get("write_mode", {}).get("allowed", [])
            self.assertNotIn("write_original", allowed, f"{tid} must never allow write_original")


# --------------------------------------------------------------------------- #
# Injection guard + slot validation
# --------------------------------------------------------------------------- #
class TestInjectionRejection(unittest.TestCase):
    """Hostile values that must NEVER reach a rendered .scr line, across every
    declared slot type. This is the literal test of "no free-text slot ever
    reaches the command line." """

    HOSTILE_VALUES = [
        "Y; QUIT",
        'Y"',
        "Y'",
        "Y(command)",
        "Y\n",
        "Y\x00",
        "Y\x7f",
        "A;B",
        "layer(1)",
    ]

    def test_enum_slot_rejects_every_hostile_value(self):
        slot_def = {"type": "enum", "values": ["Y", "N", "Y; QUIT", 'Y"', "Y'",
                                                 "Y(command)", "Y\n", "Y\x00", "Y\x7f"]}
        # even if a hostile string were (hypothetically) whitelisted as an
        # enum member, the universal gate must still reject it first.
        for hostile in self.HOSTILE_VALUES:
            with self.assertRaises(cte.TemplateError) as ctx:
                cte._validate_slot_value(slot_def, "fix_answer", hostile)
            self.assertEqual(ctx.exception.code, "INJECTION_REJECTED", msg=repr(hostile))

    def test_name_token_slot_rejects_hostile_and_path_like_values(self):
        slot_def = {"type": "name_token"}
        for hostile in self.HOSTILE_VALUES + ["../etc/passwd", "a/b", "a\\b", "a b"]:
            with self.assertRaises(cte.TemplateError):
                cte._validate_slot_value(slot_def, "layer_name", hostile)

    def test_name_token_accepts_safe_values(self):
        slot_def = {"type": "name_token"}
        for ok in ["MyLayer", "Layer_01", "A-B-C", "x"]:
            self.assertEqual(cte._validate_slot_value(slot_def, "layer_name", ok), ok)

    def test_handle_slot_takes_only_an_entity_handle(self):
        slot_def = {"type": "handle"}
        self.assertEqual(cte._validate_slot_value(slot_def, "path", "1A2"), '(handent "1A2")')
        for hostile in self.HOSTILE_VALUES + ["", "1G", "(command)"]:
            with self.assertRaises(cte.TemplateError):
                cte._validate_slot_value(slot_def, "path", hostile)

    def test_int_range_rejects_out_of_range_and_non_numeric(self):
        slot_def = {"type": "int_range", "min": 1, "max": 255}
        with self.assertRaises(cte.TemplateError):
            cte._validate_slot_value(slot_def, "color_index", 0)
        with self.assertRaises(cte.TemplateError):
            cte._validate_slot_value(slot_def, "color_index", 256)
        with self.assertRaises(cte.TemplateError):
            cte._validate_slot_value(slot_def, "color_index", "not_a_number")
        self.assertEqual(cte._validate_slot_value(slot_def, "color_index", 128), "128")

    def test_point2_accepts_pair_and_rejects_malformed(self):
        """point2 renders ONE 'x,y' token (AutoCAD point prompts consume a single
        comma-joined line -- the ARRAYPOLAR wave-1 mis-landing root cause)."""
        slot_def = {"type": "point2", "min": -1000, "max": 1000}
        self.assertEqual(cte._validate_slot_value(slot_def, "center_point", "0,0"), "0.0,0.0")
        self.assertEqual(cte._validate_slot_value(slot_def, "center_point", "1.5,-2"), "1.5,-2.0")
        for bad in ["0", "0,0,0", "a,b", "1,", ",1", "1;2"]:
            with self.assertRaises(cte.TemplateError, msg=repr(bad)):
                cte._validate_slot_value(slot_def, "center_point", bad)
        with self.assertRaises(cte.TemplateError):  # out of range component
            cte._validate_slot_value(slot_def, "center_point", "0,1001")
        for hostile in self.HOSTILE_VALUES:
            with self.assertRaises(cte.TemplateError, msg=repr(hostile)):
                cte._validate_slot_value(slot_def, "center_point", hostile)

    def test_staged_path_rejects_escape_outside_staging_root(self):
        slot_def = {"type": "staged_path"}
        with self.assertRaises(cte.TemplateError) as ctx:
            cte._validate_slot_value(slot_def, "some_path", str(ROOT / "config" / "operations.json"))
        self.assertEqual(ctx.exception.code, "VALIDATION_ERROR")

    def test_staged_path_accepts_a_path_inside_staging(self):
        slot_def = {"type": "staged_path"}
        inside = cte.STAGING_DIR / "some_run" / "input.dwg"
        result = cte._validate_slot_value(slot_def, "some_path", str(inside))
        self.assertTrue(result.startswith(str(cte.STAGING_DIR.resolve()).replace("\\", "/")))

    def test_enum_value_not_in_declared_values_is_validation_error_not_injection(self):
        slot_def = {"type": "enum", "values": ["Y", "N"]}
        with self.assertRaises(cte.TemplateError) as ctx:
            cte._validate_slot_value(slot_def, "fix_answer", "MAYBE")
        self.assertEqual(ctx.exception.code, "VALIDATION_ERROR")


# --------------------------------------------------------------------------- #
# render_script determinism + arg surface
# --------------------------------------------------------------------------- #
class TestRenderScript(unittest.TestCase):
    def setUp(self):
        self.template = {
            "command_sequence": [
                {"literal": "AUDIT"},
                {"slot": "fix_answer"},
            ],
            "slots": {
                "fix_answer": {"type": "enum", "values": ["Y"], "default": "Y"},
            },
        }

    def test_render_is_deterministic(self):
        tokens1 = cte.render_script(self.template, {"fix_answer": "Y"})
        tokens2 = cte.render_script(self.template, {"fix_answer": "Y"})
        self.assertEqual(tokens1, tokens2)
        self.assertEqual(tokens1, ["AUDIT", "Y"])

    def test_missing_required_slot_without_default_is_missing_arg(self):
        template = {
            "command_sequence": [{"slot": "no_default"}],
            "slots": {"no_default": {"type": "enum", "values": ["A"]}},
        }
        with self.assertRaises(cte.TemplateError) as ctx:
            cte.render_script(template, {})
        self.assertEqual(ctx.exception.code, "MISSING_ARG")

    def test_default_is_used_when_arg_omitted(self):
        tokens = cte.render_script(self.template, {})
        self.assertEqual(tokens, ["AUDIT", "Y"])

    def test_undeclared_slot_in_command_sequence_is_registry_error(self):
        template = {
            "command_sequence": [{"slot": "ghost"}],
            "slots": {},
        }
        with self.assertRaises(cte.TemplateError) as ctx:
            cte.render_script(template, {"ghost": "X"})
        self.assertEqual(ctx.exception.code, "INVALID_TEMPLATE_REGISTRY")

    def test_extra_unknown_arg_is_rejected_no_smuggled_lines(self):
        with self.assertRaises(cte.TemplateError) as ctx:
            cte.render_script(self.template, {"fix_answer": "Y", "extra_command": "SAVE"})
        self.assertEqual(ctx.exception.code, "UNKNOWN_ARG")

    def test_purge_template_tokens_are_all_fixed_literals(self):
        templates = cte.load_templates()
        purge = templates["maintenance.drawing.purge"]
        tokens = cte.render_script(purge, {})
        self.assertEqual(tokens, ["-PURGE", "A", "*", "N"])
        # every step in this template is a literal -- no agent-controllable
        # slot exists for the "verify each" hazard prompt.
        self.assertTrue(all("literal" in step for step in purge["command_sequence"]))


if __name__ == "__main__":
    unittest.main()
