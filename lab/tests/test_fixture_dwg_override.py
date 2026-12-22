#!/usr/bin/env python3
from __future__ import annotations

import hashlib
import os
import unittest

from places import ROOT
_REPO = str(ROOT)

import probe_reachability as pr

_FRAGMENT = "handle_provisioned_3.json"
_ENRICHED = "tests/fixtures/enriched_seed_20260716.dwg"


class TestFixtureDwgOverride(unittest.TestCase):
    def setUp(self):
        self.frag_ops = {op: fx for op, fx in pr.FIXTURES.items()
                         if fx.get("source_fragment") == _FRAGMENT}

    def test_fragment_loaded_with_dwg_override(self):
        self.assertGreater(len(self.frag_ops), 0, "fragment fixtures did not load")
        for op, fx in self.frag_ops.items():
            self.assertEqual(fx.get("dwg"), _ENRICHED, op)

    def test_override_does_not_leak_to_other_fixtures(self):
        for op, fx in pr.FIXTURES.items():
            if fx.get("source_fragment") != _FRAGMENT:
                self.assertNotEqual(fx.get("dwg"), _ENRICHED, op)

    def test_solid_tail_ops_are_covered(self):
        for op in ("compute.brep.volume", "compute.solid3d.interference",
                   "modify.entity.solid3d.boolean", "inspect.brep.from_entity"):
            self.assertIn(op, self.frag_ops, op)

    def test_enriched_seed_exists_and_matches_sha(self):
        dwg = os.path.join(_REPO, _ENRICHED)
        sha_file = dwg + ".sha256"
        self.assertTrue(os.path.isfile(dwg), "enriched seed missing")
        self.assertTrue(os.path.isfile(sha_file), "enriched seed sha256 missing")
        with open(sha_file, encoding="utf-8") as fh:
            expected = fh.read().split()[0].strip().lower()
        h = hashlib.sha256()
        with open(dwg, "rb") as fh:
            for chunk in iter(lambda: fh.read(1 << 20), b""):
                h.update(chunk)
        self.assertEqual(h.hexdigest().lower(), expected,
                         "enriched seed content drifted from its committed sha256 -- "
                         "harvested handles in handle_provisioned_3.json are no longer trustworthy")


if __name__ == "__main__":
    unittest.main()
