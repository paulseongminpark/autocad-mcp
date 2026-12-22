#!/usr/bin/env python3
from __future__ import annotations

import json
import os
import unittest

from places import ROOT
_REPO = str(ROOT)

_IR_PATH = os.path.join(_REPO, "runs", "m02_cadctl_rich", "dwg_graph_ir.json")

_HANGUL_LO = 0xAC00
_HANGUL_HI = 0xD7A3

_REPLACEMENT = "�"

_GOLDEN_LAYER_CODEPOINTS = (
    0x0058, 0x002D,
    0xD3C9, 0xBA74, 0xB3C4,
    0x0028,
    0xAE30, 0xBCF8, 0xD615,
    0x0029,
    0x0024, 0x0030, 0x0024,
    0x0054, 0x0045, 0x0058, 0x0054,
)
_GOLDEN_LAYER = "".join(chr(cp) for cp in _GOLDEN_LAYER_CODEPOINTS)


def _has_hangul(s):
    return any(_HANGUL_LO <= ord(c) <= _HANGUL_HI for c in s)


class TestNonAsciiLayerFidelity(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        if not os.path.exists(_IR_PATH):
            raise unittest.SkipTest(
                "SKIPPED_FIXTURE: native_full IR not present at %s "
                "(run the m02_cadctl_rich extraction to materialize it)"
                % _IR_PATH
            )
        with open(_IR_PATH, "r", encoding="utf-8-sig") as fh:
            cls.ir = json.load(fh)
        symtabs = cls.ir.get("symbol_tables") or {}
        cls.layers = symtabs.get("layers") or []
        cls.layer_names = [
            ly.get("name") for ly in cls.layers if isinstance(ly.get("name"), str)
        ]

    def test_layers_present(self):
        self.assertTrue(
            self.layer_names,
            "native_full IR has no symbol_tables.layers names to verify",
        )

    def test_some_layer_name_is_hangul(self):
        hangul_layers = [n for n in self.layer_names if _has_hangul(n)]
        self.assertTrue(
            hangul_layers,
            "no layer name contains any Hangul (U+AC00..U+D7A3); "
            "expected Korean layer names to be preserved",
        )

    def test_no_replacement_char_in_any_layer_name(self):
        offenders = [n for n in self.layer_names if _REPLACEMENT in n]
        self.assertEqual(
            offenders,
            [],
            "found U+FFFD replacement char in layer name(s) -> real decode "
            "loss (reported by code point, not terminal rendering): %r"
            % [[hex(ord(c)) for c in n] for n in offenders],
        )

    def test_golden_hangul_layer_present(self):
        self.assertIn(
            _GOLDEN_LAYER,
            self.layer_names,
            "proven-golden Hangul layer absent. Expected code points %r; "
            "present layer name code points: %r"
            % (
                [hex(cp) for cp in _GOLDEN_LAYER_CODEPOINTS],
                [[hex(ord(c)) for c in n] for n in self.layer_names],
            ),
        )

    def test_every_layer_name_roundtrips_utf8(self):
        for n in self.layer_names:
            with self.subTest(layer=ascii(n)):
                self.assertEqual(
                    n.encode("utf-8").decode("utf-8"),
                    n,
                    "layer name failed UTF-8 round-trip: %r"
                    % [hex(ord(c)) for c in n],
                )


if __name__ == "__main__":
    unittest.main(verbosity=2)
