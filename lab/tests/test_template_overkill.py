#!/usr/bin/env python3
from __future__ import annotations

import unittest


import command_template_engine as cte

TEMPLATE_ID = "maintenance.drawing.overkill"


class TestOverkillTemplate(unittest.TestCase):
    def setUp(self):
        self.templates = cte.load_templates()
        self.assertIn(
            TEMPLATE_ID, self.templates,
            f"{TEMPLATE_ID!r} not found via load_templates() -- is "
            "config/command_templates/maintenance.drawing.overkill.json present?",
        )
        self.template = self.templates[TEMPLATE_ID]

    def test_loaded_via_dropin_registry(self):
        self.assertEqual(self.template["template_id"], TEMPLATE_ID)

    def test_write_mode_excludes_write_original(self):
        allowed = self.template["write_mode"]["allowed"]
        self.assertNotIn("write_original", allowed)
        self.assertTrue(set(allowed) <= {"read", "write_copy"})

    def test_hostile_tolerance_slot_rejected(self):
        hostile = '1.0"); (command "FORMAT" "C:") ('
        with self.assertRaises(cte.TemplateError) as cm:
            cte.render_script(self.template, {"tolerance": hostile})
        self.assertIn(cm.exception.code, ("INJECTION_REJECTED", "VALIDATION_ERROR"))


if __name__ == "__main__":
    unittest.main(verbosity=2)
