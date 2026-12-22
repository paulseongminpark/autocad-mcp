from __future__ import annotations

import json
import os
import shutil
import subprocess
import sys

from tests.unit.test_autocad_router_provenance_contract import (
    ROOT, ROUTER, _make_no_cad_router_home)

SHELLS = [exe for exe in ("powershell", "pwsh") if shutil.which(exe)]


class Router:
    def __init__(self, tmp_path):
        self.home, self.config, self.engine = _make_no_cad_router_home(tmp_path)
        self.drawing = self.home / "request.dwg"
        self.drawing.write_bytes(b"contract-dwg")
        self.shell = SHELLS[0]

    def write(self, name, text):
        path = self.home / name
        path.write_text(text, encoding="utf-8")
        return str(path)

    def replace_console(self, source):
        script = self.write("console.py", source)
        self.engine.write_text('@"%s" "%s" %%*\r\n' % (sys.executable, script),
                               encoding="ascii")

    def __call__(self, action, *args, timeout=60):
        env = dict(os.environ, ARIADNE_ACAD_ENGINE_PATH=str(self.engine))
        env.pop("ARIADNE_NATIVE_ACAD_BIN_DIR", None)
        completed = subprocess.run(
            [self.shell, "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass",
             "-File", str(ROUTER), "-Action", action, "-Intent", "dwg",
             "-InputPath", str(self.drawing), "-RouterHome", str(self.home),
             "-ConfigPath", str(self.config), "-PythonExe", sys.executable, *args],
            cwd=ROOT, env=env, text=True, encoding="utf-8", errors="replace",
            stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
            timeout=timeout, check=False)
        assert completed.returncode == 0, completed.stderr
        return json.loads(completed.stdout)

    @property
    def launched(self):
        return (self.home / "engine-launched.txt").exists()

    @property
    def left_behind(self):
        return [path for name in ("runs", "staging")
                for path in (self.home / name).glob("*")]
