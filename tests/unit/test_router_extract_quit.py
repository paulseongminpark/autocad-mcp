from __future__ import annotations

import json
import os
import subprocess
import sys

import pytest

from tests.unit.test_autocad_router_provenance_contract import (
    ROOT, ROUTER, _make_no_cad_router_home, _powershell)

CONSOLE_THAT_ASKS_BEFORE_DISCARDING = r'''
import json, os, sys, time

script = open(sys.argv[sys.argv.index("/s") + 1], encoding="utf-16").read()
lines = script.splitlines()
wanted = {"ARIADNE_DWG_GEOM_EXTRACT": "ARIADNE_DWG_GEOM_OUT",
          "ARIADNE_DWG_DBX_EXTRACT": "ARIADNE_DWG_GEOM_OUT",
          "SDKDWGXTRACT": "SDK_DWG_EXTRACT_OUT"}
for line in lines:
    if line in wanted:
        with open(os.environ[wanted[line]], "w", encoding="utf-8") as out:
            json.dump({"status": "ok", "summary": {"entity_count": 1}}, out)
if lines[lines.index("QUIT") + 1:][:1] != ["Y"]:
    time.sleep(30)
'''


@pytest.mark.parametrize("extract_mode, winner", [
    ("objectdbx", "dbx"), ("geometry_native", "arx"), ("summary", "autolisp"),
])
def test_extraction_ends_when_the_console_asks_about_unsaved_changes(
        tmp_path, extract_mode, winner):
    home, config, engine = _make_no_cad_router_home(tmp_path)
    console = home / "console.py"
    console.write_text(CONSOLE_THAT_ASKS_BEFORE_DISCARDING, encoding="utf-8")
    engine.write_text('@"%s" "%s" %%*\r\n' % (sys.executable, console), encoding="ascii")
    drawing = home / "request.dwg"
    drawing.write_bytes(b"contract-dwg")
    env = dict(os.environ, ARIADNE_ACAD_ENGINE_PATH=str(engine))
    env.pop("ARIADNE_NATIVE_ACAD_BIN_DIR", None)

    completed = subprocess.run(
        [_powershell(), "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass",
         "-File", str(ROUTER), "-Action", "run", "-Intent", "dwg",
         "-ExtractMode", extract_mode, "-InputPath", str(drawing),
         "-RouterHome", str(home), "-ConfigPath", str(config),
         "-PythonExe", sys.executable],
        cwd=ROOT, env=env, text=True, encoding="utf-8", errors="replace",
        stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL,
        timeout=20, check=False)

    answer = json.loads(completed.stdout)
    assert answer["status"] == "PASS"
    assert answer["execution"]["engine_output"]["winning_engine"] == winner
