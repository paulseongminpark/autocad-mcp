from __future__ import annotations

import json
import subprocess
import sys
import time
import uuid
import winreg
from pathlib import Path

import pytest

_TOOLS = Path(__file__).resolve().parents[2] / "tools"
if str(_TOOLS) not in sys.path:
    sys.path.insert(0, str(_TOOLS))

import acad_dialog_settings  # noqa: E402
import command_template_engine  # noqa: E402
import probe_dcm  # noqa: E402

from tests.unit.no_cad_router import SHELLS, Router  # noqa: E402
from tests.unit.test_autocad_router_provenance_contract import _function_source  # noqa: E402

FIXED = r"R26.0\ACAD-A101:412\FixedProfile\General Configuration"
PROFILE = r"R26.0\ACAD-A101:412\Profiles\<<미지정 프로파일>>\General Configuration"

CONSOLE = r'''
import os, sys, time, winreg

def quiet():
    for path, name in %(places)r:
        with winreg.CreateKey(winreg.HKEY_CURRENT_USER, %(root)r + "\\" + path) as key:
            winreg.SetValueEx(key, name, 0, winreg.REG_DWORD, 0)

quiet()
open(%(started)r, "w").close()
if %(mode)r == "hang":
    time.sleep(8)
while %(mode)r == "wait" and not os.path.exists(%(go)r):
    time.sleep(0.05)
if %(mode)r in ("exit", "wait"):
    quiet()
sys.exit(3 if %(mode)r == "crash" else 0)
'''


class Profile:
    def __init__(self, root):
        self.root = root

    def put(self, path, name, value):
        with winreg.CreateKey(winreg.HKEY_CURRENT_USER, self.root + "\\" + path) as key:
            if value is not None:
                winreg.SetValueEx(key, name, 0, winreg.REG_DWORD, value)

    def get(self, path, name):
        with winreg.OpenKey(winreg.HKEY_CURRENT_USER, self.root + "\\" + path) as key:
            try:
                return winreg.QueryValueEx(key, name)[0]
            except FileNotFoundError:
                return None

    @property
    def values(self):
        return self.get(FIXED, "FileDialog"), self.get(PROFILE, "ReportError")

    @values.setter
    def values(self, pair):
        self.put(FIXED, "FileDialog", pair[0])
        self.put(PROFILE, "ReportError", pair[1])


def _delete_tree(path):
    with winreg.OpenKey(winreg.HKEY_CURRENT_USER, path) as key:
        names = [winreg.EnumKey(key, i) for i in range(winreg.QueryInfoKey(key)[0])]
    for name in names:
        _delete_tree(path + "\\" + name)
    winreg.DeleteKey(winreg.HKEY_CURRENT_USER, path)


@pytest.fixture
def profile(monkeypatch):
    root = r"Software\autocad-mcp-test-" + uuid.uuid4().hex
    monkeypatch.setenv("ARIADNE_ACAD_PROFILE_ROOT", root)
    profile = Profile(root)
    profile.values = (1, 1)
    yield profile
    _delete_tree(root)


@pytest.fixture
def router(tmp_path):
    return Router(tmp_path)


def _console(router, profile, mode="exit"):
    started, go = router.home / "started", router.home / "go"
    router.replace_console(CONSOLE % {
        "places": [(FIXED, "FileDialog"), (PROFILE, "ReportError")],
        "root": profile.root, "mode": mode, "started": str(started), "go": str(go)})
    return started, go


@pytest.mark.parametrize("before", [(1, 1), (0, 1), (None, None)])
@pytest.mark.parametrize("mode", ["exit", "crash"])
def test_a_router_run_leaves_the_users_dialog_settings_alone(router, profile, before, mode):
    _delete_tree(profile.root)
    profile.values = before
    started, _ = _console(router, profile, mode)

    router("run", "-Operation", "managed.contract")

    assert started.exists()
    assert profile.values == before


def test_a_run_cut_off_by_its_time_limit_leaves_them_alone(router, profile):
    started, _ = _console(router, profile, "hang")
    script = router.write("mine.scr", "QUIT\n")

    answer = router("run", "-Script", script, "-ScriptTimeoutMs", "4000")

    assert answer["execution"]["engine_exit_code"] == -2
    assert started.exists()
    assert profile.values == (1, 1)


def test_overlapping_runs_remember_the_users_value_not_the_consoles(router, profile):
    started, go = _console(router, profile, "wait")
    with acad_dialog_settings.kept():
        profile.values = (0, 0)
        running = subprocess.Popen(
            [sys.executable, "-c",
             "import sys; sys.path.insert(0, sys.argv[1])\n"
             "from pathlib import Path\n"
             "from tests.unit.no_cad_router import Router\n"
             "router = Router.__new__(Router)\n"
             "router.home = Path(sys.argv[2])\n"
             "router.config = Path(sys.argv[3])\n"
             "router.engine = Path(sys.argv[4])\n"
             "router.drawing = router.home / 'request.dwg'\n"
             "router.shell = 'powershell'\n"
             "router('run', '-Operation', 'managed.contract')\n",
             str(_TOOLS.parent), str(router.home), str(router.config), str(router.engine)],
            cwd=_TOOLS.parent, stdin=subprocess.DEVNULL)
        deadline = time.monotonic() + 40
        while not started.exists() and time.monotonic() < deadline:
            time.sleep(0.05)
    assert started.exists()
    assert profile.values == (1, 1)

    go.write_text("")

    assert running.wait(60) == 0
    assert profile.values == (1, 1)


def test_a_command_template_run_leaves_them_alone(router, profile, monkeypatch, tmp_path):
    started, _ = _console(router, profile)
    monkeypatch.setattr(command_template_engine, "resolve_engine", lambda: str(router.engine))

    command_template_engine.run_template(
        "maintenance.drawing.audit", {}, str(router.drawing), run_dir=str(tmp_path / "run"))

    assert started.exists()
    assert profile.values == (1, 1)


def test_the_constraint_probe_leaves_them_alone(router, profile):
    started, _ = _console(router, profile)

    probe_dcm.run_probe(engine=str(router.engine), fixture=str(router.drawing), timeout=30)

    assert started.exists()
    assert profile.values == (1, 1)


def test_a_script_for_the_users_own_autocad_puts_them_back_after_the_job():
    completed = subprocess.run(
        [SHELLS[0], "-NoProfile", "-NonInteractive", "-Command",
         _function_source("Get-QuietDialogLines")
         + "\nGet-QuietDialogLines @('THE_JOB', 'ITS_ANSWER')"],
        stdin=subprocess.DEVNULL, capture_output=True, text=True, timeout=30, check=True)
    lines = completed.stdout.splitlines()

    job = lines.index("THE_JOB")
    assert lines[job + 1] == "ITS_ANSWER"
    assert "FILEDIA" in lines[0] and "REPORTERROR" in lines[0]
    assert "(setvar (car one) 0)" in "".join(lines[:job])
    assert "(setvar (car one) (cdr one))" in "".join(lines[job + 2:])
