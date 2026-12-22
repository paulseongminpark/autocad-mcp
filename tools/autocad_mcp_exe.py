import json
import os
import subprocess

HOME = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SCHEMA = "autocad_mcp."


def command():
    path = os.environ.get("AUTOCAD_MCP_EXE") or os.path.join(HOME, "prebuilt", "autocad-mcp.exe")
    if not os.path.isfile(path):
        raise FileNotFoundError(f"{path} is missing; build it with: dotnet publish {HOME}\\src\\AutocadMcp.Host -c Release -o {HOME}\\prebuilt")
    return [path]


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
