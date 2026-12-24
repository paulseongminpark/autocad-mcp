import io
import json
import os
import shutil
import subprocess
import sys
import tempfile
import time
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
        self.assertEqual("-", call["argv"][-1])
        return " ".join(call["argv"][:-1]), json.loads(call["stdin"])


class Methods(Faked):
    def test_each_method_calls_its_command_with_its_arguments(self):
        cad = cadctl.Cad()
        here = str(self.folder / "평면도.json")
        Path(here).write_text("{}", encoding="utf-8")
        cases = [
            (cad.status, (), {}, "status", {"schema_version": 1}),
            (cad.inspect, (Path("평면 1.dwg"), Path("out"), "extract"), {}, "inspect",
             {"dwg": "평면 1.dwg", "out": "out", "mode": "extract", "include_rich": False}),
            (cad.query, (here, "select 1"), {}, "query", {"ir": here, "sql": "select 1"}),
            (cad.get_entity, (here, 285), {}, "get-entity", {"ir": here, "handle": "285"}),
            (cad.validate, (here,), {}, "validate", {"ir": here}),
            (cad.registry_list, (), {}, "registry list", {}),
            (cad.registry_coverage, (), {}, "registry coverage", {}),
            (cad.registry_explain, ("inspect.layers",), {}, "registry explain", {"op_id": "inspect.layers"}),
            (cad.run_operation, ("a.b", {}, "read", "d.dwg", "o"), {}, "run",
             {"op_id": "a.b", "args": {}, "write_mode": "read", "dwg": "d.dwg", "out": "o"}),
            (cad.run_operation, ("a.b",), {}, "run", {"op_id": "a.b"}),
            (cad.run_command_template, ("t", {"x": 1}, "d.dwg"), {}, "template",
             {"template_id": "t", "slots": {"x": 1}, "dwg": "d.dwg"}),
            (cad.patch_dry_run, ({"patch_id": "p"},), {}, "patch dry-run", {"patch": {"patch_id": "p"}}),
            (cad.patch_apply_staged, ({}, "d.dwg", "o"), {}, "patch apply-staged",
             {"patch": {}, "dwg_path": "d.dwg", "out_dir": "o"}),
            (cad.anchor_set, ("d.dwg", "2A", {"뜻": "벽"}, "o"), {"author_agent": "a", "tags": ["t"]}, "anchor set",
             {"dwg": "d.dwg", "handle": "2A", "body": {"뜻": "벽"}, "author_agent": "a", "tags": ["t"], "out": "o"}),
            (cad.anchor_clear, ("d.dwg", "2A", "o"), {"author_agent": "a"}, "anchor clear",
             {"dwg": "d.dwg", "handle": "2A", "author_agent": "a", "out": "o"}),
            (cad.anchor_get, (here, "2A"), {}, "anchor get", {"ir": here, "handle": "2A"}),
            (cad.anchor_list, (here,), {}, "anchor list", {"ir": here}),
            (cad.diff_before_after, (here, here), {}, "diff", {"pre_ir": here, "post_ir": here}),
            (cad.visual_report, ("ir.json",), {}, "visual", {"source_ref": "ir.json", "kind": "png"}),
            (cad.inspect_display_membership, ("d.dwg", ["A-WALL"]), {}, "membership",
             {"dwg": "d.dwg", "target_layers": ["A-WALL"], "geometry_scope": "strict_layer_entities_v1", "timeout": 240}),
            (cad.live_status, (), {}, "live status", {}),
        ]
        for method, args, keywords, verb, expected in cases:
            with self.subTest(verb=verb):
                self.assertEqual("ok", method(*args, **keywords)["status"])
                self.assertEqual((verb, expected), self.sent())

    def test_module_functions_are_the_methods(self):
        cadctl.query("a.json", "select 1")
        self.assertEqual(("query", {"ir": "a.json", "sql": "select 1"}), self.sent())
        cadctl.run_operation("a.b", out_dir="o")
        self.assertEqual(("run", {"op_id": "a.b", "out": "o"}), self.sent())

    def test_a_contradicting_status_request_raises_before_anything_starts(self):
        for keywords in ({"schema_version": 3}, {"schema_version": True}, {"expected_revision": "0" * 40}):
            with self.subTest(keywords), self.assertRaises(ValueError):
                cadctl.status(**keywords)
        self.assertEqual([], self.calls())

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
        self.assertEqual(("patch dry-run", {"patch": {"patch_id": "p"}}), self.sent())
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
        errors.flush()
        return code, output.buffer.getvalue().decode("utf-8"), errors.buffer.getvalue().decode("utf-8")

    def test_words_output_and_exit_code_pass_through(self):
        for code in (0, 1, 2):
            with self.subTest(code):
                self.environ({"FAKE_REPLY": '{"status":"blocked","reason":"없음"}', "FAKE_EXIT": str(code), "FAKE_ERRORS": "note"})
                self.assertEqual((code, '{"status":"blocked","reason":"없음"}', "note"),
                                 self.run_cli("inspect", "--dwg", "평면.dwg", "--out", "o", "--include-rich"))
        self.assertEqual(["inspect", "--dwg", "평면.dwg", "--out", "o", "--include-rich"], self.calls()[-1]["argv"])

    def test_help_text_passes_through(self):
        self.environ({"FAKE_REPLY": "usage: autocad-mcp"})
        self.assertEqual((0, "usage: autocad-mcp"), self.run_cli("--help")[:2])

    def test_a_result_left_in_a_file_is_printed(self):
        kept = self.folder / "native_cad_job_result.json"
        kept.write_text('{"result":{"handle":"2A"}}', encoding="utf-8")
        self.reply(status="ok", result=None, result_ref=str(kept))
        self.assertEqual({"handle": "2A"}, json.loads(self.run_cli("run", "--op", "a.b")[1])["result"])


class Entrances(Faked):
    def test_serve_hands_the_streams_to_the_executable(self):
        self.patch(exe, "lasting_command", lambda: ["copy.exe"])
        with mock.patch.object(cadagent_mcp.subprocess, "run") as run:
            run.return_value.returncode = 0
            self.assertEqual(0, cadagent_mcp.serve())
        self.assertEqual(["copy.exe", "serve"], run.call_args.args[0])
        self.assertIs(sys.stdin, run.call_args.kwargs["stdin"])

    def test_a_copy_that_may_not_start_leaves_the_server_to_the_original(self):
        self.patch(exe, "lasting_command", lambda: [str(self.folder / "blocked.exe")])
        with mock.patch.object(sys, "stdin", subprocess.DEVNULL), mock.patch.object(sys, "stdout", subprocess.DEVNULL), mock.patch.object(sys, "stderr", subprocess.DEVNULL):
            self.assertEqual(0, cadagent_mcp.serve())
        self.assertEqual("serve", self.calls()[-1]["argv"][-1])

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


class LastingCopy(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory(prefix="사본-")
        self.addCleanup(folder.cleanup)
        self.folder = Path(folder.name)
        self.program = self.folder / "저장소" / "prebuilt" / "autocad-mcp.exe"
        (self.program.parent / "2027").mkdir(parents=True)
        (self.program.parent / "2027" / "engine.dll").write_bytes(b"engine")
        self.program.write_bytes(b"one")
        for patcher in (mock.patch.object(exe, "PROGRAM", self.program), mock.patch.dict(os.environ, {"AUTOCAD_MCP_LOCAL": str(self.folder / "local")})):
            patcher.start()
            self.addCleanup(patcher.stop)
        os.environ.pop("AUTOCAD_MCP_EXE", None)

    def copies(self):
        return sorted(p.name for p in (self.folder / "local" / "program").iterdir())

    def test_the_same_program_is_copied_once_and_whole(self):
        first, again = Path(*exe.lasting_command()), Path(*exe.lasting_command())
        self.assertEqual((first, b"one", b"engine"), (again, first.read_bytes(), (first.parent / "2027" / "engine.dll").read_bytes()))
        self.assertEqual([first.parent.name], self.copies())

    def test_another_engine_makes_another_copy(self):
        first = Path(*exe.lasting_command())
        (self.program.parent / "2027" / "engine.dll").write_bytes(b"newer")
        self.assertEqual({first.parent.name, Path(*exe.lasting_command()).parent.name}, set(self.copies()))
        self.assertEqual(2, len(self.copies()))

    def test_only_our_copies_that_nobody_used_for_a_month_go_when_a_new_one_comes(self):
        for name, days, holds in (("0123456789ab", 31, "2025/AutocadMcp.Engine.dll"), ("0123456789ab.4321", 31, "2027/AutocadMcp.Engine.dll"), ("0123456789ac", 29, "2027/AutocadMcp.Engine.dll"),
                                  ("housing 2025", 400, "2027/AutocadMcp.Engine.dll"), ("0123456789ab2", 400, "2027/AutocadMcp.Engine.dll"), ("202511010930", 400, "areas.txt")):
            copy = self.folder / "local" / "program" / name
            (copy / holds).parent.mkdir(parents=True)
            (copy / holds).write_bytes(b"")
            os.utime(copy, (time.time() - days * 86400,) * 2)
        self.assertEqual(sorted([Path(*exe.lasting_command()).parent.name, "0123456789ac", "0123456789ab2", "202511010930", "housing 2025"]), self.copies())

    def test_the_original_serves_where_no_copy_can_be_made(self):
        (self.folder / "local").write_text("not a folder", encoding="utf-8")
        self.assertEqual([str(self.program)], exe.lasting_command())

    def test_a_chosen_executable_is_started_where_it_is(self):
        with mock.patch.dict(os.environ, {"AUTOCAD_MCP_EXE": sys.executable}):
            self.assertEqual([sys.executable], exe.lasting_command())


class Missing(unittest.TestCase):
    def test_a_missing_executable_says_how_to_build_it(self):
        with mock.patch.dict(os.environ, {"AUTOCAD_MCP_EXE": "no-such.exe"}), self.assertRaisesRegex(FileNotFoundError, "build.ps1"):
            cadctl.registry_coverage()


@unittest.skipUnless(os.environ.get("AUTOCAD_MCP_EXE") or (Path(exe.HOME) / "prebuilt" / "autocad-mcp.exe").is_file(), "autocad-mcp.exe is not built")
class Built(unittest.TestCase):
    def setUp(self):
        patcher = mock.patch.dict(os.environ)
        patcher.start()
        self.addCleanup(patcher.stop)
        os.environ.pop("AUTOCAD_MCP_HOME", None)

    def test_korean_arguments_come_back_as_sent(self):
        self.assertEqual("없는.연산", cadctl.registry_explain("없는.연산")["operation"])

    def test_no_command_is_a_usage_error_and_does_not_start_the_server(self):
        done = exe.run([], timeout=60)
        self.assertEqual((2, b""), (done.returncode, done.stdout))
        self.assertIn(b"required: command", done.stderr)

    def test_the_methods_answer_with_the_command_shapes(self):
        with tempfile.TemporaryDirectory(prefix="도면-") as folder:
            gone = str(Path(folder) / "없음.json")
            self.assertEqual(("autocad_mcp.cadctl.validate.v1", "blocked"), (cadctl.validate(gone)["schema"], cadctl.validate(gone)["status"]))
            self.assertEqual("blocked", cadctl.inspect_display_membership("d.dwg", [])["status"].lower())
            self.assertEqual("blocked", cadctl.run_command_template("maintenance.drawing.purge", {})["status"])

    @unittest.skipUnless(exe.PROGRAM.is_file(), "prebuilt/autocad-mcp.exe is not built")
    def test_the_program_of_the_repository_can_be_replaced_while_a_server_runs(self):
        os.environ.pop("AUTOCAD_MCP_EXE", None)
        with tempfile.TemporaryDirectory(prefix="서버-", ignore_cleanup_errors=True) as folder:
            os.environ["AUTOCAD_MCP_LOCAL"] = str(Path(folder, "local"))
            shutil.copytree(exe.PROGRAM.parent, Path(folder, "prebuilt"), copy_function=shutil.copyfile)
            for file in ("tools/cadagent_mcp.py", "tools/autocad_mcp_exe.py", "config/operations.json"):
                Path(folder, file).parent.mkdir(exist_ok=True)
                shutil.copyfile(TOOLS.parent / file, Path(folder, file))
            with subprocess.Popen([sys.executable, str(Path(folder, "tools", "cadagent_mcp.py")), "--serve"], stdin=subprocess.PIPE, stdout=subprocess.PIPE, encoding="utf-8") as server:
                server.stdin.write('{"jsonrpc":"2.0","id":1,"method":"ping"}\n')
                server.stdin.flush()
                self.assertEqual(1, json.loads(server.stdout.readline())["id"])
                for file in Path(folder, "prebuilt").rglob("*.*"):
                    with open(file, "r+b"):
                        pass
                server.stdin.close()
            self.assertEqual(0, server.returncode)

    @unittest.skipUnless(exe.PROGRAM.is_file(), "prebuilt/autocad-mcp.exe is not built")
    def test_a_copied_program_uses_the_engine_it_was_copied_with(self):
        os.environ.pop("AUTOCAD_MCP_EXE", None)
        with tempfile.TemporaryDirectory(prefix="엔진-", ignore_cleanup_errors=True) as folder:
            os.environ["AUTOCAD_MCP_LOCAL"] = folder
            copy, = exe.lasting_command()
            Path(folder, "config").mkdir()
            Path(folder, "config", "operations.json").write_bytes((TOOLS.parent / "config" / "operations.json").read_bytes())
            told = json.loads(subprocess.run([copy, "status"], capture_output=True, env=exe.environment(folder)).stdout)
        self.assertTrue(told["engine"]["present"])

    def test_the_self_test_speaks_to_the_server(self):
        output = io.TextIOWrapper(io.BytesIO(), encoding="utf-8")
        with mock.patch.object(sys, "stdout", output):
            code = cadagent_mcp.selftest()
        output.flush()
        self.assertEqual(0, code)
        self.assertIn("SELFTEST_OK | tools=20", output.buffer.getvalue().decode("utf-8"))


if __name__ == "__main__":
    unittest.main()
