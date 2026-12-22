from __future__ import annotations

import pytest

from tests.unit.no_cad_router import Router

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
    router = Router(tmp_path)
    router.replace_console(CONSOLE_THAT_ASKS_BEFORE_DISCARDING)

    answer = router("run", "-ExtractMode", extract_mode, timeout=20)

    assert answer["status"] == "PASS"
    assert answer["execution"]["engine_output"]["winning_engine"] == winner
