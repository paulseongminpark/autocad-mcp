import hashlib
import json
import os
import re
import shutil
import subprocess
import time
from pathlib import Path

HOME = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SCHEMA = "autocad_mcp."
PROGRAM = Path(HOME, "prebuilt", "autocad-mcp.exe")
COPY, MADE = re.compile(r"[0-9a-f]{12}(\.\d+)?"), "AutocadMcp.*.dll"
UNUSED = 30 * 24 * 3600


def command():
    path = os.environ.get("AUTOCAD_MCP_EXE") or str(PROGRAM)
    if not os.path.isfile(path):
        raise FileNotFoundError(f"{path} is missing; build it with {HOME}\\build.ps1")
    return [path]


def lasting_command():
    if os.environ.get("AUTOCAD_MCP_EXE") or not PROGRAM.is_file():
        return command()
    files = {str(file.relative_to(PROGRAM.parent)): file.read_bytes() for file in sorted(PROGRAM.parent.rglob("*")) if file.is_file()}
    mark = hashlib.sha256(b"".join(name.encode() + data for name, data in files.items())).hexdigest()[:12]
    local = os.environ.get("AUTOCAD_MCP_LOCAL") or os.path.join(os.environ.get("LOCALAPPDATA") or os.path.expanduser("~/AppData/Local"), "autocad-mcp")
    copy = Path(local, "program", mark)
    try:
        _place(files, copy)
    except OSError:
        if not copy.is_dir():
            return command()
    return [str(copy / PROGRAM.name)]


def _place(files, copy):
    if copy.is_dir():
        return os.utime(copy)
    made = copy.with_name(f"{copy.name}.{os.getpid()}")
    try:
        for name, data in files.items():
            (made / name).parent.mkdir(parents=True, exist_ok=True)
            (made / name).write_bytes(data)
        made.rename(copy)
    except OSError:
        shutil.rmtree(made, ignore_errors=True)
        raise
    for old in copy.parent.iterdir():
        if COPY.fullmatch(old.name) and time.time() - old.stat().st_mtime > UNUSED and any(old.rglob(MADE)):
            _forget(old)


def _forget(program):
    try:
        (program / PROGRAM.name).unlink(missing_ok=True)
    except OSError:
        return
    shutil.rmtree(program, ignore_errors=True)


def environment(home=None):
    chosen = dict(os.environ)
    if home:
        chosen["AUTOCAD_MCP_HOME"] = os.path.abspath(home)
    else:
        chosen.setdefault("AUTOCAD_MCP_HOME", HOME)
    return chosen


def run(words, given=b"", home=None, timeout=None):
    return subprocess.run([*command(), *words], input=given, capture_output=True, env=environment(home), timeout=timeout)


def fill(answer):
    ref = answer.get("result_ref")
    if not (isinstance(ref, str) and answer.get("result", False) is None and os.path.isfile(ref)):
        return False
    with open(ref, encoding="utf-8-sig") as file:
        answer["result"] = json.load(file).get("result")
    return True


def call(verb, arguments, home=None, timeout=None):
    done = run([*verb.split(), "-"], json.dumps(arguments).encode("ascii"), home, timeout)
    try:
        answer = json.loads(done.stdout)
    except ValueError:
        raise RuntimeError(f"{verb}: autocad-mcp exited {done.returncode}: {done.stderr.decode('utf-8', 'replace').strip()}")
    fill(answer)
    return answer
