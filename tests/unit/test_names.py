import re
import subprocess
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
OLD = re.compile(r"ariadne", re.I)
ALLOWED = re.compile(
    r"ariadne\.(?:e2[._]|e1[._]|e15[._]|semantic\.|wsd_eval)"
    r"|ARIADNE_(?:P3B_TAIL|XDATA_1004_TEST|ANCHOR|NATIVE)\b"
)
SEALED = ("tools/e2/", "config/e2_", "schemas/e2_", "tests/AutocadMcp.Tests/data/", "tests/parity/")
READS_OLD_FILES = {"src/AutocadMcp.Ir/Names.cs", "tests/unit/test_names.py"}


def test_the_old_name_is_only_where_old_files_need_it():
    tracked = subprocess.run(["git", "ls-files"], cwd=ROOT, capture_output=True, text=True, encoding="utf-8", check=True).stdout.splitlines()
    found = []
    for name in tracked:
        if name.startswith(SEALED) or name in READS_OLD_FILES or not (ROOT / name).is_file():
            continue
        if OLD.search(name):
            found.append(name)
        text = (ROOT / name).read_bytes().decode("utf-8", "ignore")
        if OLD.search(ALLOWED.sub("", text)):
            found.append(name)
    assert found == []
