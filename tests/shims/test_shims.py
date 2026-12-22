import io
import json
import os
import sys
import tempfile
import unittest
from pathlib import Path
from unittest import mock

TOOLS = Path(__file__).resolve().parents[2] / "tools"
sys.path.insert(0, str(TOOLS))

import autocad_mcp_exe as exe
import cadagent_mcp
import cadctl
import cadctl_cli
import patch_engine
import run_job

FAKE = Path(__file__).with_name("fake_autocad_mcp.py")


class Faked(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory(prefix="얇은 층-")
        self.addCleanup(folder.cleanup)
        self.folder = Path(folder.name)
        self.log = self.folder / "calls.jsonl"
        self.patch(exe, "command", lambda: [sys.executable, str(FAKE)])
        self.environ({"FAKE_LOG": str(self.log), "FAKE_REPLY": '{"status":"ok"}'})

    def patch(self, target, name, value):
        patcher = mock.patch.object(target, name, value)
        patcher.start()
        self.addCleanup(patcher.stop)

    def environ(self, values):
        patcher = mock.patch.dict(os.environ, values)
        patcher.start()
        self.addCleanup(patcher.stop)

    def reply(self, **answer):
        self.environ({"FAKE_REPLY": json.dumps(answer)})

    def calls(self):
        return [json.loads(line) for line in self.log.read_text(encoding="utf-8").splitlines()] if self.log.exists() else []

    def sent(self):
        call = self.calls()[-1]
        self.assertEqual(["call", call["argv"][1], "-"], call["argv"])
        return call["argv"][1], json.loads(call["stdin"])


class Methods(Faked):
    def test_each_method_sends_its_tool_and_arguments(self):
        cad = cadctl.Cad()
        here = str(self.folder / "평면도.json")
        Path(here).write_text("{}", encoding="utf-8")
        cases = [
            (cad.status, (), {}, "cad.status", {"schema_version": 1}),
            (cad.inspect, (Path("평면 1.dwg"), Path("out"), "extract"), {}, "cad.inspect_drawing",
             {"dwg": "평면 1.dwg", "out": "out", "mode": "extract", "include_rich": False}),
            (cad.query, (here, "select 1"), {}, "cad.query_entities", {"ir": here, "sql": "select 1"}),
            (cad.get_entity, (here, 285), {}, "cad.get_entity", {"ir": here, "handle": "285"}),
            (cad.registry_list, (), {}, "cad.registry_list", {}),
            (cad.registry_coverage, (), {}, "cad.registry_status", {}),
            (cad.registry_explain, ("inspect.layers",), {}, "cad.registry_explain", {"op_id": "inspect.layers"}),
            (cad.run_operation, ("a.b", {}, "read", "d.dwg", "o"), {}, "cad.run_operation",
             {"op_id": "a.b", "args": {}, "write_mode": "read", "dwg": "d.dwg", "out": "o"}),
            (cad.run_operation, ("a.b",), {}, "cad.run_operation", {"op_id": "a.b"}),
            (cad.run_command_template, ("t", {"x": 1}, "d.dwg"), {}, "cad.run_command_template",
             {"template_id": "t", "slots": {"x": 1}, "dwg": "d.dwg"}),
            (cad.patch_dry_run, ({"patch_id": "p"},), {}, "cad.patch_dry_run", {"patch": {"patch_id": "p"}}),
            (cad.patch_apply_staged, ({}, "d.dwg", "o"), {}, "cad.patch_apply_staged",
             {"patch": {}, "dwg_path": "d.dwg", "out_dir": "o"}),
            (cad.anchor_set, ("d.dwg", "2A", {"뜻": "벽"}, "o"), {"author_agent": "a", "tags": ["t"]}, "cad.anchor_set",
             {"dwg": "d.dwg", "handle": "2A", "body": {"뜻": "벽"}, "author_agent": "a", "tags": ["t"], "out": "o"}),
            (cad.anchor_clear, ("d.dwg", "2A", "o"), {"author_agent": "a"}, "cad.anchor_clear",
             {"dwg": "d.dwg", "handle": "2A", "author_agent": "a", "out": "o"}),
            (cad.anchor_get, (here, "2A"), {}, "cad.anchor_get", {"ir": here, "handle": "2A"}),
            (cad.anchor_list, (here,), {}, "cad.anchor_list", {"ir": here}),
            (cad.diff_before_after, (here, here), {}, "cad.diff_before_after", {"pre_ir": here, "post_ir": here}),
            (cad.visual_report, ("ir.json",), {}, "cad.visual_report", {"source_ref": "ir.json", "kind": "png"}),
            (cad.inspect_display_membership, ("d.dwg", ["A-WALL"]), {}, "cad.inspect_display_membership",
             {"dwg": "d.dwg", "target_layers": ["A-WALL"], "geometry_scope": "strict_layer_entities_v1", "timeout": 240}),
            (cad.live_status, (), {}, "cad.live_status", {}),
        ]
        for method, args, keywords, tool, expected in cases:
            with self.subTest(tool=tool):
                self.assertEqual("ok", method(*args, **keywords)["status"])
                self.assertEqual((tool, expected), self.sent())

    def test_module_functions_are_the_methods(self):
        cadctl.query("a.json", "select 1")
        self.assertEqual(("cad.query_entities", {"ir": "a.json", "sql": "select 1"}), self.sent())
        cadctl.run_operation("a.b", out_dir="o")
        self.assertEqual(("cad.run_operation", {"op_id": "a.b", "out": "o"}), self.sent())

    def test_a_contradicting_status_request_raises_before_anything_starts(self):
        for keywords in ({"schema_version": 3}, {"schema_version": True}, {"expected_revision": "0" * 40}):
            with self.subTest(keywords), self.assertRaises(ValueError):
                cadctl.status(**keywords)
        self.assertEqual([], self.calls())

    def test_missing_files_are_blocked_without_starting_anything(self):
        gone = str(self.folder / "없음.json")
        self.assertEqual("blocked", cadctl.validate(gone)["status"])
        answer = cadctl.diff_before_after(gone, gone)
        self.assertEqual(("blocked", gone), (answer["status"], answer["pre_ir"]))
        self.assertEqual([], self.calls())

    def test_a_validation_report_is_wrapped_as_before(self):
        ir = self.folder / "dwg_graph_ir.json"
        ir.write_text("{}", encoding="utf-8")
        self.reply(schema="ariadne.validation_report.v1", status="fail")
        answer = cadctl.validate(str(ir))
        self.assertEqual(("ariadne.cadctl.validate.v1", "ok", "fail"), (answer["schema"], answer["status"], answer["report"]["status"]))
        self.assertEqual({"ir": str(ir), "run_dir": str(self.folder)}, self.sent()[1])

    def test_a_result_left_in_a_file_is_read_back(self):
        kept = self.folder / "native_cad_job_result.json"
        kept.write_text(json.dumps({"result": {"records": ["벽" * 10]}}, ensure_ascii=False), encoding="utf-8-sig")
        self.reply(status="ok", result=None, result_ref=str(kept))
        self.assertEqual(["벽" * 10], cadctl.run_operation("a.b")["result"]["records"])
        self.reply(status="ok", result={"n": 1}, result_ref=str(kept))
        self.assertEqual({"n": 1}, cadctl.run_operation("a.b")["result"])

    def test_large_arguments_arrive_whole(self):
        cadctl.query("a.json", "벽" * 100_000)
        self.assertEqual("벽" * 100_000, self.sent()[1]["sql"])

    def test_output_that_is_not_an_answer_raises_with_what_was_said(self):
        self.environ({"FAKE_REPLY": "crashed", "FAKE_EXIT": "3", "FAKE_ERRORS": "boom"})
        with self.assertRaisesRegex(RuntimeError, "exited 3: boom"):
            cadctl.query("a.json", "select 1")

    def test_a_template_that_takes_too_long_is_an_error(self):
        self.environ({"FAKE_SLEEP": "5"})
        self.assertEqual("error", cadctl.run_command_template("t", {}, "d.dwg", timeout_sec=0.3)["status"])

    def test_patch_engine_passes_batch_options_only_when_given(self):
        patch_engine.dry_run_plan({"patch_id": "p"})
        self.assertEqual(("cad.patch_dry_run", {"patch": {"patch_id": "p"}}), self.sent())
        patch_engine.apply_staged({}, Path("d.dwg"), "o")
        self.assertEqual({"patch": {}, "dwg_path": "d.dwg", "out_dir": "o"}, self.sent()[1])
        patch_engine.apply_staged({}, "d.dwg", "o", batch_options={"enabled": True})
        self.assertEqual({"enabled": True}, self.sent()[1]["batch"])

    def test_the_home_folder_is_handed_to_the_executable(self):
        with mock.patch.dict(os.environ):
            os.environ.pop("AUTOCAD_MCP_HOME", None)
            cadctl.live_status()
            self.assertEqual(exe.HOME, self.calls()[-1]["home"])
            cadctl.Cad(self.folder).live_status()
            self.assertEqual(str(self.folder), self.calls()[-1]["home"])
            os.environ["AUTOCAD_MCP_HOME"] = "chosen"
            cadctl.live_status()
            self.assertEqual("chosen", self.calls()[-1]["home"])


class CommandLine(Faked):
    def run_cli(self, *argv):
        output = io.TextIOWrapper(io.BytesIO(), encoding="utf-8")
        errors = io.TextIOWrapper(io.BytesIO(), encoding="utf-8")
        with mock.patch.object(sys, "stdout", output), mock.patch.object(sys, "stderr", errors):
            code = cadctl_cli.main(list(argv))
        output.flush()
        return code, output.buffer.getvalue().decode("utf-8")

    def test_words_are_handed_on_and_only_an_error_status_exits_1(self):
        for status, code in (("ok", 0), ("blocked", 0), ("not_implemented", 0), ("error", 1)):
            with self.subTest(status):
                self.reply(status=status)
                self.assertEqual(code, self.run_cli("inspect", "--dwg", "평면.dwg", "--out", "o", "--include-rich")[0])
        self.assertEqual(["inspect", "--dwg", "평면.dwg", "--out", "o", "--include-rich"], self.calls()[-1]["argv"])

    def test_the_exit_code_of_a_usage_error_is_kept(self):
        self.environ({"FAKE_REPLY": "", "FAKE_EXIT": "2", "FAKE_ERRORS": "usage:"})
        self.assertEqual(2, self.run_cli("explode")[0])

    def test_diff_without_two_files_is_blocked(self):
        code, text = self.run_cli("diff", "--before", "a.json")
        self.assertEqual((0, "blocked"), (code, json.loads(text)["status"]))
        self.assertEqual([], self.calls())

    def test_validate_keeps_its_wrapped_shape(self):
        ir = self.folder / "ir.json"
        ir.write_text("{}", encoding="utf-8")
        self.reply(schema="ariadne.validation_report.v1", status="pass")
        code, text = self.run_cli("validate", f"--ir={ir}")
        self.assertEqual((0, "pass"), (code, json.loads(text)["report"]["status"]))

    def test_a_result_left_in_a_file_is_printed(self):
        kept = self.folder / "native_cad_job_result.json"
        kept.write_text('{"result":{"handle":"2A"}}', encoding="utf-8")
        self.reply(status="ok", result=None, result_ref=str(kept))
        self.assertEqual({"handle": "2A"}, json.loads(self.run_cli("run", "--op", "a.b")[1])["result"])


class Entrances(Faked):
    def test_serve_hands_the_streams_to_the_executable(self):
        with mock.patch.object(cadagent_mcp.subprocess, "run") as run:
            run.return_value.returncode = 0
            self.assertEqual(0, cadagent_mcp.serve())
        self.assertEqual("serve", run.call_args.args[0][-1])
        self.assertIs(sys.stdin, run.call_args.kwargs["stdin"])

    def test_native_results_are_read_strictly(self):
        def written(text, name="r.json"):
            path = self.folder / name
            path.write_bytes(text.encode("utf-8"))
            return str(path)

        good = written('\ufeff{"result": {"층": 1}}')
        document, path, digest = run_job._capture_native_result_document(good)
        self.assertEqual(({"result": {"층": 1}}, good, 64), (document, path, len(digest)))
        for bad in ('{"a":1,"a":2}', '{"a":NaN}', '{"a":Infinity}', "[1]", "{"):
            with self.subTest(bad):
                self.assertIsNone(run_job._capture_native_result_document(written(bad)))
        for path in ("r.json", "", None, str(self.folder / "gone.json")):
            with self.subTest(path=path):
                self.assertIsNone(run_job._capture_native_result_document(path))


class Missing(unittest.TestCase):
    def test_a_missing_executable_says_how_to_build_it(self):
        with mock.patch.dict(os.environ, {"AUTOCAD_MCP_EXE": "no-such.exe"}), self.assertRaisesRegex(FileNotFoundError, "dotnet publish"):
            cadctl.registry_coverage()


@unittest.skipUnless((Path(exe.HOME) / "prebuilt" / "autocad-mcp.exe").is_file(), "prebuilt/autocad-mcp.exe is not built")
class Built(unittest.TestCase):
    def setUp(self):
        patcher = mock.patch.dict(os.environ)
        patcher.start()
        self.addCleanup(patcher.stop)
        os.environ.pop("AUTOCAD_MCP_HOME", None)
        os.environ.pop("AUTOCAD_MCP_EXE", None)

    def test_korean_arguments_come_back_as_sent(self):
        self.assertEqual("없는.연산", cadctl.registry_explain("없는.연산")["operation"])

    def test_the_self_test_speaks_to_the_server(self):
        output = io.TextIOWrapper(io.BytesIO(), encoding="utf-8")
        with mock.patch.object(sys, "stdout", output):
            code = cadagent_mcp.selftest()
        output.flush()
        self.assertEqual(0, code)
        self.assertIn("SELFTEST_OK | tools=19", output.buffer.getvalue().decode("utf-8"))


if __name__ == "__main__":
    unittest.main()
