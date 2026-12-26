import re
import subprocess
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
HERE = "tests/unit/test_names.py"
OLD = re.compile(r"ariadne", re.I)
INSIDE_A_DRAWING = re.compile(r"ARIADNE_P3B_TAIL(?:_LS)?\b")
ABOUT_THAT_DRAWING = (
    "lab/build_enriched_fixture.py",
    "lab/measure/",
    "lab/tests/test_build_enriched_fixture_provenance.py",
    "tests/AutocadMcp.Compare/cases/",
)


def test_the_old_name_is_gone():
    tracked = subprocess.run(["git", "ls-files"], cwd=ROOT, capture_output=True, text=True, encoding="utf-8", check=True).stdout.splitlines()
    found = []
    for name in tracked:
        if name == HERE or not (ROOT / name).is_file():
            continue
        text = (ROOT / name).read_bytes().decode("utf-8", "ignore")
        if name.startswith(ABOUT_THAT_DRAWING):
            text = INSIDE_A_DRAWING.sub("", text)
        if OLD.search(name) or OLD.search(text):
            found.append(name)
    assert found == []
