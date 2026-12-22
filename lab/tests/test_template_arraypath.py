from __future__ import annotations

import os
import unittest


import command_template_engine as cte  # noqa: E402


class TestArrayPathTemplate(unittest.TestCase):
    def test_template_loads_and_blocks_hostile_values(self):
        templates = cte.load_templates()
        self.assertIn("define.arraypath", templates)

        template = templates["define.arraypath"]
        self.assertNotIn("write_original", template["write_mode"]["allowed"])

        with self.assertRaises(cte.TemplateError) as ctx:
            cte._reject_if_hostile("7;QUIT", "item_count")

        self.assertEqual(ctx.exception.code, "INJECTION_REJECTED")


if __name__ == "__main__":
    unittest.main()
