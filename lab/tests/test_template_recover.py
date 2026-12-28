#!/usr/bin/env python3
from __future__ import annotations

import unittest


import command_template_engine as cte

TEMPLATE_ID = "maintenance.drawing.recover"


class TestRecoverTemplateRegistered(unittest.TestCase):
    def test_load_templates_includes_recover(self):
        templates = cte.load_templates()
        self.assertIn(TEMPLATE_ID, templates)

    def test_recover_command_sequence_starts_with_recover_literal(self):
        template = cte.load_templates()[TEMPLATE_ID]
        first_step = template["command_sequence"][0]
        self.assertEqual(first_step.get("literal"), "_RECOVER")


class TestRecoverWriteModeExcludesWriteOriginal(unittest.TestCase):
    def test_write_mode_allowed_excludes_write_original(self):
        template = cte.load_templates()[TEMPLATE_ID]
        allowed = template["write_mode"]["allowed"]
        self.assertNotIn("write_original", allowed)
        self.assertTrue(set(allowed) <= {"read", "write_copy"})
        self.assertIn(template["write_mode"]["default"], allowed)


class TestRecoverHostileSlotRejected(unittest.TestCase):
    HOSTILE_VALUES = [
        "input.dwg; QUIT",
        'input.dwg"',
        "input.dwg'",
        "input.dwg(command)",
        "input.dwg\n",
        "input.dwg\x00",
        "input.dwg\x7f",
        "../../etc/passwd",
    ]

    def setUp(self):
        self.template = cte.load_templates()[TEMPLATE_ID]

    def test_hostile_value_in_recover_target_path_is_rejected(self):
        for hostile in self.HOSTILE_VALUES:
            with self.assertRaises(cte.TemplateError) as ctx:
                cte.render_script(self.template, {"recover_target_path": hostile})
            self.assertIn(
                ctx.exception.code,
                ("INJECTION_REJECTED", "VALIDATION_ERROR"),
                msg=repr(hostile),
            )

    def test_safe_staged_path_is_accepted(self):
        inside = cte.STAGING_DIR / "tmpl_maintenance_drawing_recover_00000000_000000_000" / "input.dwg"
        tokens = cte.render_script(self.template, {"recover_target_path": str(inside)})
        self.assertEqual(tokens[0], "_RECOVER")
        self.assertTrue(tokens[1].startswith(str(cte.STAGING_DIR.resolve()).replace("\\", "/")))


if __name__ == "__main__":
    unittest.main(verbosity=2)
