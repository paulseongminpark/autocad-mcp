#!/usr/bin/env python3
from __future__ import annotations

import os
import unittest

from places import LAB
_GATE_SELFTEST_DIR = os.path.join(LAB, "tests", "gate_selftest")

from gate_selftest import adversarial_fixtures as af
import cad_op_gate


class TestGateSelftestIsWiredIntoUnitRun(unittest.TestCase):
    def test_gate_selftest_directory_exists(self):
        self.assertTrue(os.path.isdir(_GATE_SELFTEST_DIR),
                        "lab/tests/gate_selftest/ (F3-self) is missing")

    def test_exactly_five_adversarial_cases(self):
        self.assertEqual(len(af.CASES), 5)

    def test_every_case_matches_its_pinned_exit_code(self):
        for name, runner, expected_exit, expected_status in af.CASES:
            with self.subTest(case=name):
                result = runner()
                self.assertEqual(result["exit_code"], expected_exit,
                                 "%s: expected exit %d, got %r" % (name, expected_exit, result))
                self.assertEqual(result["status"], expected_status)

    def test_mostly_exit_4_shape(self):
        counts = {}
        for _name, runner, _exit, _status in af.CASES:
            result = runner()
            counts[result["exit_code"]] = counts.get(result["exit_code"], 0) + 1
        self.assertEqual(counts, {cad_op_gate.EXIT_HOLLOW: 4, cad_op_gate.EXIT_IRRECONSTRUCTIBLE: 1})


if __name__ == "__main__":
    unittest.main(verbosity=2)
