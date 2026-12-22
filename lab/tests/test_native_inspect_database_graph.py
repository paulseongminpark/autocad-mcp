#!/usr/bin/env python3
from __future__ import annotations

import hashlib
import os
import tempfile
import unittest

from places import ROOT
_REPO = str(ROOT)

_ACCORECONSOLE = r"C:\Program Files\Autodesk\AutoCAD 2027\accoreconsole.exe"

_TRUTHFUL_STATUSES = {"ok", "blocked", "partial", "unavailable", "not_implemented"}


def _accoreconsole_present():
    if os.path.isfile(_ACCORECONSOLE):
        return True
    from shutil import which
    return which("accoreconsole") is not None or which("accoreconsole.exe") is not None


def _find_sample_dwg():
    candidates = [
        os.path.join(_REPO, "samples", "input.dwg"),
        os.path.join(_REPO, "tests", "fixtures", "input.dwg"),
    ]
    for c in candidates:
        if os.path.isfile(c):
            return c
    for root, _dirs, files in os.walk(_REPO):
        for f in files:
            if f.lower().endswith(".dwg"):
                return os.path.join(root, f)
    return None


def _sha256(path):
    h = hashlib.sha256()
    with open(path, "rb") as fh:
        for chunk in iter(lambda: fh.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


class TestNativeInspectIntegration(unittest.TestCase):
    def setUp(self):
        if not _accoreconsole_present():
            self.skipTest("SKIPPED_ENV: no AutoCAD (accoreconsole not found)")
        self.sample = _find_sample_dwg()
        if not self.sample:
            self.skipTest("SKIPPED_ENV: no sample DWG available to inspect")
        import cadctl
        self.cad = cadctl.Cad()

    def test_native_inspect_reads_the_original_and_is_consistent(self):
        original = self.sample
        sha_before = _sha256(original)
        size_before = os.path.getsize(original)

        with tempfile.TemporaryDirectory(prefix="native_inspect_") as out_dir:
            env = self.cad.inspect(original, out_dir, mode="graph")

            self.assertEqual(env.get("schema"), "autocad_mcp.cadctl.inspect.v1")
            self.assertIn(
                env.get("status"), _TRUTHFUL_STATUSES,
                "inspect returned a non-truthful status: %r (reason=%r)"
                % (env.get("status"), env.get("reason")),
            )

            for key in ("stdout", "stderr"):
                ref = env.get(key)
                if ref is not None:
                    self.assertTrue(os.path.isfile(ref),
                                    "%s captured path does not exist: %s" % (key, ref))
            self.assertTrue(os.path.isfile(os.path.join(out_dir, "cad_job.json")))
            self.assertTrue(os.path.isfile(os.path.join(out_dir, "cad_result.json")))

            if env.get("status") == "ok":
                ir_path = env.get("dwg_graph_ir")
                self.assertTrue(ir_path and os.path.isfile(ir_path),
                                "ok inspect but IR missing: %r" % ir_path)
                import ir_builder
                ir = ir_builder.load_ir(ir_path)
                self.assertEqual(ir.get("schema"), "autocad_mcp.dwg_graph_ir.v1")
                self.assertEqual(
                    ir["diagnostics"]["entity_count"], len(ir["entities"]),
                    "native IR violates the entity-count truth gate",
                )
                if env.get("entity_count") is not None:
                    self.assertEqual(env["entity_count"],
                                     ir["diagnostics"]["entity_count"])
                self.assertIsNone(env.get("staged_copy"), "inspect made a copy")
                self.assertEqual(
                    os.path.normcase(ir["source"]["dwg_path"]),
                    os.path.normcase(os.path.realpath(original)),
                )

        self.assertEqual(_sha256(original), sha_before,
                         "ORIGINAL DWG WAS MODIFIED (sha256 changed) -- invariant breach")
        self.assertEqual(os.path.getsize(original), size_before,
                         "ORIGINAL DWG size changed -- invariant breach")


if __name__ == "__main__":
    unittest.main()
