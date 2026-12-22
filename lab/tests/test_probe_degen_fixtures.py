"""WHY: the 2026-07-07 live sweep exposed no-CAD regressions that should stay
pinned in unit tests.

First, 24 RUNNABLE_BUT_DEGENERATE rows were pure fixture-authoring misses: the
native handler already reads real caller args, but FIXTURES had no entry, so
the empty-arg control call's created:true fake success stood as the final
class. 23 of those 24 were legitimately promoted with an authored valid-arg
fixture. The 24th, write.entity.solid3d.loft, was promoted in the first pass
too but reverted by a 2026-07-08 adversarial review (reports-20261222:reports/
crash_triage_20260707.md): its only candidate fixture (width/depth/top_width/
top_depth/height) just rescales the SAME synthetic same-profile rectangle the
{} empty-arg call's own defaults already produce via createLoftedSolid() -- it
does not demonstrate a materially different code path, so promoting it would
be gaming the RUNNABLE classifier rather than proving non-degeneracy. Its
solid3d siblings, revolve (a 270 deg OPEN solid vs. the handler's 360 deg
CLOSED default) and sweep (a distinct swept path vs. the handler's default
straight extrusion), DO exercise materially different topology/code paths and
stay promoted. These tests assert the 23 promotable ops now have fixtures,
that write.entity.solid3d.loft plus six architecturally-blocked ops stay
fixtureless (7 total excluded), and that each fixture names only arguments the
operation registry gives that very op.

Second, the isolated harness used to share one timeout budget across both probe
legs. The fix is per-leg budgeting. A stubbed leg runner here proves both legs
receive the full timeout and that a second-leg timeout reports which leg
exceeded budget and how long the completed first leg took.

This file is stdlib-only, pytest-discoverable, and never touches AutoCAD.
"""
from __future__ import annotations

import unittest
from pathlib import Path
from unittest import mock

from places import ROOT
_ROOT = ROOT
import probe_reachability as pr  # noqa: E402
from envelopes import ran


PROMOTABLE_OPS = (
    "write.dimstyle.create",
    "write.entity.attribdef",
    "write.entity.face",
    "write.entity.nurbsurface",
    "write.entity.point",
    "write.entity.ray",
    "write.entity.shape",
    "write.entity.solid2d",
    "write.entity.solid3d.extrude",
    "write.entity.solid3d.primitive",
    "write.entity.solid3d.revolve",
    "write.entity.solid3d.sweep",
    "write.entity.subdmesh",
    "write.entity.surface",
    "write.entity.table",
    "write.entity.tolerance",
    "write.entity.trace",
    "write.entity.xline",
    "write.linetype.create",
    "write.textstyle.create",
    "write.ucs.create",
    "write.view.create",
    "write.vport.create",
)

NON_PROMOTABLE_OPS = (
    "write.entity.body",
    "define.assocaction.create",
    "define.constraint.group",
    "editor.react.events",
    "live.overrule.enable",
    "live.reactor.enable",
    "write.entity.solid3d.loft",
)


def _ok_env(created: bool) -> dict:
    return ran("x", {
        "created": created,
        "class": "AcDbLine",
        "handle": "8F8D",
        "layer": "AUTOCAD_MCP_F1_PROBE",
        "modelspace_entities_after": 1,
    }, path=r"C:\stage\result.dwg")


class ProbeDegenerateFixtureTests(unittest.TestCase):
    def test_promotable_ops_have_fixtures_with_real_handler_keys(self) -> None:
        operations = {op["id"]: op for op in pr.load_operations()}
        for op_id in PROMOTABLE_OPS:
            with self.subTest(op_id=op_id):
                self.assertIn(op_id, pr.FIXTURES)
                args = pr.FIXTURES[op_id]["args"]
                self.assertTrue(args)
                self.assertLessEqual(set(args), set(operations[op_id]["args"]["properties"]))

    def test_promotable_and_excluded_op_counts(self) -> None:
        """Net promoted rows from the 2026-07-07 sweep: 23 (was 24 before the
        2026-07-08 adversarial review reverted write.entity.solid3d.loft --
        gaming the classifier, see reports-20261222:reports/crash_triage_20260707.md). The
        deferred/no-fixture set is 7."""
        self.assertEqual(len(PROMOTABLE_OPS), 23)
        self.assertEqual(len(NON_PROMOTABLE_OPS), 7)
        self.assertIn("write.entity.solid3d.loft", NON_PROMOTABLE_OPS)
        self.assertNotIn("write.entity.solid3d.loft", PROMOTABLE_OPS)

    def test_non_promotable_ops_stay_fixtureless(self) -> None:
        for op_id in NON_PROMOTABLE_OPS:
            with self.subTest(op_id=op_id):
                self.assertNotIn(op_id, pr.FIXTURES)

    def test_per_leg_timeout_uses_full_budget_and_names_timed_out_leg(self) -> None:
        calls: list[tuple[str, float]] = []

        def fake_run_probe_leg(op_id, dwg_path, out_dir, *, fixture, timeout_sec):
            calls.append((Path(out_dir).name, timeout_sec))
            if Path(out_dir).name == "empty":
                return _ok_env(True), 47.2
            return {"_probe_timeout": True}, 60.0

        with mock.patch.object(pr, "_run_probe_leg", side_effect=fake_run_probe_leg):
            payload = pr._run_isolated(
                "write.entity.point",
                _ROOT / "tests" / "fixtures" / "native_sample.dwg",
                _ROOT / "runs" / "unit_probe_timeout",
                {"position": {"x": 3.5, "y": 4.5, "z": 0.0}},
                60.0,
            )

        self.assertEqual(calls, [("empty", 60.0), ("valid", 60.0)])
        agg = pr.classify_op_result(payload)
        self.assertEqual(agg["class"], pr.ATTENDED_ONLY)
        self.assertEqual(
            agg["valid_arg_probe"]["reason"],
            "valid-arg leg exceeded 60.0s (empty-arg leg completed in 47.2s)",
        )


if __name__ == "__main__":
    unittest.main()
