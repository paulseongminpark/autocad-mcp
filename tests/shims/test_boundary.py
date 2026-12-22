import ast
import re
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
TOOLS = ROOT / "tools"
LAB = ROOT / "lab"
ENTRANCES = {"autocad_mcp_exe", "cadagent_mcp", "cadctl", "cadctl_cli", "cadctl_writes", "patch_engine", "run_job", "run_route"}
PRODUCT_TEXT = ["src/AutocadMcp.*/**/*.cs", "src/AutocadMcp.*/*.csproj", "tools/**/*.py", "tools/**/*.ps1",
                "config/**/*.json", "*.ps1", "*.props", "*.slnx"]


def modules(folder):
    return {p.stem for p in folder.glob("*.py")} | {p.parent.name for p in folder.glob("*/__init__.py")}


def imports(path):
    for node in ast.walk(ast.parse(path.read_text(encoding="utf-8-sig"))):
        if isinstance(node, ast.Import):
            yield from (name.name.split(".")[0] for name in node.names)
        elif isinstance(node, ast.ImportFrom) and not node.level:
            yield node.module.split(".")[0]
        elif isinstance(node, ast.Call) and node.args and isinstance(node.args[0], ast.Constant):
            called = getattr(node.func, "attr", getattr(node.func, "id", ""))
            if called in ("import_module", "__import__", "_import_optional") and isinstance(node.args[0].value, str):
                yield node.args[0].value.split(".")[0]


def test_the_product_does_not_import_lab():
    only_lab = modules(LAB) - modules(TOOLS)
    found = {f"{path.relative_to(ROOT)}: {name}" for path in TOOLS.rglob("*.py")
             for name in set(imports(path)) & only_lab - modules(path.parent)}
    assert found == set()


def test_the_product_names_no_path_in_lab():
    into_lab = re.compile(r"(?<![\w.-])lab[\\/]+\w|[\"']lab[\"']")
    told_to_the_caller = re.compile(r'"script":"lab/\w+\.py"')
    found = {f"{path.relative_to(ROOT)}: {line.strip()[:120]}" for pattern in PRODUCT_TEXT for path in ROOT.glob(pattern)
             for line in path.read_text(encoding="utf-8-sig").splitlines()
             if into_lab.search(told_to_the_caller.sub("", line))}
    assert found == set()


def test_lab_calls_only_the_entrances_of_the_product():
    inside = modules(TOOLS) - modules(LAB) - ENTRANCES
    found = {f"{path.relative_to(ROOT)}: {name}" for path in LAB.rglob("*.py") for name in set(imports(path)) & inside}
    assert found == set()


def test_one_file_says_where_lab_and_the_entrances_are():
    arithmetic = re.compile(r"sys\.path|\bparents\[")
    found = {str(path.relative_to(LAB)) for path in LAB.rglob("*.py") if arithmetic.search(path.read_text(encoding="utf-8-sig"))}
    assert found == {"places.py"}
