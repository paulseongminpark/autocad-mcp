#!/usr/bin/env python3
from __future__ import annotations

import unittest


import op_roundtrip_probe as probe


def _ir_with(section: str, key: str, name: str) -> dict:
    return {section: {key: [{"name": name, "probe_marker": True}]}}


_CASES = (
    ("_layer_by_name", lambda name: _ir_with("symbol_tables", "layers", name)),
    ("_dimstyle_by_name", lambda name: _ir_with("symbol_tables", "dim_styles", name)),
    ("_ucs_by_name", lambda name: _ir_with("symbol_tables", "ucs", name)),
    ("_view_by_name", lambda name: _ir_with("symbol_tables", "views", name)),
    ("_vport_by_name", lambda name: _ir_with("symbol_tables", "viewports", name)),
    ("_linetype_by_name", lambda name: _ir_with("symbol_tables", "linetypes", name)),
    ("_textstyle_by_name", lambda name: _ir_with("symbol_tables", "text_styles", name)),
    ("_block_definition_by_name",
     lambda name: {"block_definitions": [{"name": name, "probe_marker": True}]}),
)


class TestSymbolTableLookupIsCaseInsensitive(unittest.TestCase):
    def test_all_eight_helpers_find_a_differently_cased_query(self):
        for func_name, build_ir in _CASES:
            with self.subTest(helper=func_name):
                func = getattr(probe, func_name)
                ir = build_ir("WALL")
                rec = func(ir, "wall")
                self.assertIsNotNone(
                    rec,
                    f"{func_name}: stored name 'WALL' not found by query 'wall' "
                    "(case-insensitive symbol-table lookup expected)",
                )
                self.assertTrue(rec.get("probe_marker"))

    def test_all_eight_helpers_still_find_exact_case_match(self):
        for func_name, build_ir in _CASES:
            with self.subTest(helper=func_name):
                func = getattr(probe, func_name)
                ir = build_ir("WALL")
                rec = func(ir, "WALL")
                self.assertIsNotNone(rec, f"{func_name}: exact-case match regressed")

    def test_all_eight_helpers_return_none_for_absent_name(self):
        for func_name, build_ir in _CASES:
            with self.subTest(helper=func_name):
                func = getattr(probe, func_name)
                ir = build_ir("WALL")
                rec = func(ir, "door")
                self.assertIsNone(
                    rec,
                    f"{func_name}: unrelated name 'door' must not match 'WALL'",
                )

    def test_all_eight_helpers_return_first_match_on_duplicate_names(self):
        for func_name, build_ir in _CASES:
            with self.subTest(helper=func_name):
                func = getattr(probe, func_name)
                ir = build_ir("WALL")
                section = next(iter(ir.values()))
                section_list = section if isinstance(section, list) else next(iter(section.values()))
                section_list.append({"name": "wall", "probe_marker": "second"})
                rec = func(ir, "wall")
                self.assertEqual(rec.get("probe_marker"), True,
                                  f"{func_name}: must return the FIRST match, not a later duplicate")


if __name__ == "__main__":
    unittest.main()
