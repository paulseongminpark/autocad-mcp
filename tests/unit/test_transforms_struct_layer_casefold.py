#!/usr/bin/env python3
from __future__ import annotations

import os
import sys
import tempfile
import unittest
from pathlib import Path

_THIS = os.path.dirname(os.path.abspath(__file__))
_REPO = os.path.dirname(os.path.dirname(_THIS))
for _p in (_REPO, os.path.join(_REPO, "tools", "e2", "meta")):
    if _p not in sys.path:
        sys.path.insert(0, _p)

import ezdxf
import transforms_struct as ts


def _doc_with_case_divergent_layer() -> "ezdxf.document.Drawing":
    doc = ezdxf.new("R2010")
    doc.layers.add("WALL")
    msp = doc.modelspace()
    msp.add_line((0.0, 0.0), (1.0, 1.0), dxfattribs={"layer": "wall"})
    return doc


class TestCollectLayerNamesCaseInsensitiveDedupe(unittest.TestCase):
    def test_table_entry_and_entity_literal_differing_only_in_case_collapse(self):
        doc = _doc_with_case_divergent_layer()
        names = ts._collect_layer_names(doc)
        wall_variants = [n for n in names if n.casefold() == "wall"]
        self.assertEqual(
            len(wall_variants), 1,
            f"'WALL' (table) and 'wall' (entity literal) are the SAME real "
            f"layer but _collect_layer_names returned them as separate "
            f"names: {names}",
        )


class TestRenameLayerTableCaseDuplicateKeys(unittest.TestCase):
    def test_case_duplicate_layer_map_keys_apply_once_without_exception(self):
        doc = ezdxf.new("R2010")
        doc.layers.add("WALL")
        layer_map = {"WALL": "L001", "wall": "L002"}
        try:
            ts._rename_layer_table(doc, layer_map)
        except ezdxf.DXFTableEntryError as exc:
            self.fail(
                f"_rename_layer_table raised {exc!r} processing the second "
                "case-duplicate key against an already-removed table entry"
            )
        final_names = {layer.dxf.name for layer in doc.layers}
        self.assertFalse(
            "WALL" in final_names or "wall" in final_names,
            f"the real WALL layer should have been renamed exactly once: {final_names}",
        )
        applied = final_names & {"L001", "L002"}
        self.assertEqual(
            len(applied), 1,
            f"expected exactly ONE of L001/L002 applied (single real layer, "
            f"processed once), got {applied}",
        )


class TestRenameLayersEndToEnd(unittest.TestCase):
    def test_entity_literal_case_variant_still_remapped(self):
        with tempfile.TemporaryDirectory(prefix="s5b_casefold_") as td:
            td_path = Path(td)
            src = td_path / "fixture.dxf"
            doc = _doc_with_case_divergent_layer()
            doc.saveas(str(src))

            dst = td_path / "renamed.dxf"
            layer_map = ts.rename_layers(src, dst, "anonymize", seed=1)

            doc_r = ezdxf.readfile(str(dst))
            lines = [e for e in doc_r.modelspace() if e.dxftype() == "LINE"]
            self.assertEqual(len(lines), 1)
            remapped_layer = str(lines[0].dxf.layer)
            self.assertNotEqual(
                remapped_layer.casefold(), "wall",
                f"entity's case-variant layer literal 'wall' was not "
                f"remapped by layer_map={layer_map} (still {remapped_layer!r})",
            )
            self.assertTrue(
                doc_r.layers.has_entry(remapped_layer),
                f"remapped entity layer {remapped_layer!r} has no matching "
                "table entry",
            )


if __name__ == "__main__":
    unittest.main()
