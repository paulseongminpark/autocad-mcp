import re
import subprocess
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
HERE = "tests/unit/test_names.py"
OLD = re.compile(r"ariadne", re.I)


def test_the_old_name_is_gone():
    tracked = subprocess.run(["git", "ls-files"], cwd=ROOT, capture_output=True, text=True, encoding="utf-8", check=True).stdout.splitlines()
    found = [name for name in tracked if name != HERE and (ROOT / name).is_file() and (OLD.search(name) or OLD.search((ROOT / name).read_bytes().decode("utf-8", "ignore")))]
    assert found == []
