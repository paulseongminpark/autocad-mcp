#!/usr/bin/env python3
from __future__ import annotations

import json
import os
import subprocess
import sys
import tempfile
import unittest

from places import ROOT
_REPO = str(ROOT)

_CLI = os.path.join(_REPO, "tools", "cadctl_cli.py")


def _run_cli(args, cwd):
    proc = subprocess.run(
        [sys.executable, _CLI] + args,
        cwd=cwd,
        capture_output=True,
        text=True,
        timeout=120,
    )
    return proc.returncode, proc.stdout, proc.stderr


class TestWalkingSkeleton(unittest.TestCase):
    def setUp(self):
        import ir_builder
        self.tmp = tempfile.mkdtemp(prefix="walking_skeleton_")
        self.ir_path = os.path.join(self.tmp, "dwg_graph_ir.json")
        ir_builder.write_ir(ir_builder.make_fixture_ir(), self.ir_path)
        self.assertTrue(os.path.isfile(self.ir_path))

    def tearDown(self):
        try:
            for root, _dirs, files in os.walk(self.tmp, topdown=False):
                for f in files:
                    os.remove(os.path.join(root, f))
                os.rmdir(root)
        except OSError:
            pass

    def test_cli_query_exits_zero_and_round_trips(self):
        code, out, err = _run_cli(
            ["query", "--ir", self.ir_path, "--sql", "SELECT COUNT(*) FROM entities"],
            cwd=self.tmp,
        )
        self.assertEqual(code, 0, "cadctl query exited %d\nstderr:\n%s" % (code, err))
        payload = json.loads(out)
        self.assertEqual(payload["status"], "ok",
                         "query status not ok: %r" % payload.get("status"))
        self.assertEqual(payload["rows"], [[3]])

    def test_cli_validate_exits_zero(self):
        code, out, err = _run_cli(["validate", "--ir", self.ir_path], cwd=self.tmp)
        self.assertEqual(code, 0, "cadctl validate exited %d\nstderr:\n%s" % (code, err))
        payload = json.loads(out)
        self.assertEqual(payload["status"], "ok",
                         "validate envelope status not ok: %r" % payload.get("status"))
        report = payload["report"]
        self.assertEqual(report["schema"], "autocad_mcp.validation_report.v1")
        count_gate = next(g for g in report["gates"]
                          if g["id"] == "entity_count_consistency")
        self.assertEqual(count_gate["status"], "pass")

    def test_cli_validate_is_deterministic_across_runs(self):
        def verdicts():
            code, out, _err = _run_cli(["validate", "--ir", self.ir_path], cwd=self.tmp)
            self.assertEqual(code, 0)
            rep = json.loads(out)["report"]
            return [(g["id"], g["status"]) for g in rep["gates"]]
        self.assertEqual(verdicts(), verdicts(),
                         "CLI validate is not deterministic across subprocess runs")

    def test_cli_query_missing_ir_is_blocked_but_exits_zero(self):
        missing = os.path.join(self.tmp, "no_such_ir.json")
        code, out, _err = _run_cli(
            ["query", "--ir", missing, "--sql", "SELECT 1"], cwd=self.tmp,
        )
        self.assertEqual(code, 0, "blocked answer should exit 0, got %d" % code)
        self.assertEqual(json.loads(out)["status"], "blocked")


if __name__ == "__main__":
    unittest.main()
