from __future__ import annotations

import ast
import json
import subprocess
import sys
from pathlib import Path

import pytest
from jsonschema import Draft202012Validator

from tools.e2 import company_gnn_canonical_frame
from tools.e2 import company_gnn_intervention
from tools.e2 import company_pair_intervention
from tools.e2.qualification.sealed_executor import refusal_receipt


REPO = Path(__file__).resolve().parents[2]


def test_shared_refusal_receipt_has_one_valid_schema() -> None:
    receipt = refusal_receipt(
        requested_receipt_schema="e2.legacy_receipt.v1",
        experiment_id=None,
        entrypoint="tests.legacy.run",
        claim_boundary="sealed execution required",
    )
    schema = json.loads(
        (REPO / "schemas" / "e2_sealed_execution_refusal.v1.schema.json").read_text(
            encoding="utf-8"
        )
    )

    assert list(Draft202012Validator(schema).iter_errors(receipt)) == []
    assert receipt["experiment_id"] is None
    assert receipt["input_accessed"] is False
    assert receipt["output_accessed"] is False


@pytest.mark.parametrize(
    ("script", "arguments"),
    [
        ("meta/battery_cli.py", ["run", "--drawings", ".", "--staging", ".", "--detector-cmd", "echo x> {marker} & rem {{dxf}} {{out}}",
                                 "--transforms", "rotate", "--budget-drawings", "1", "--timeout-s", "9", "--out-xlsx", "{marker}.xlsx"]),
        ("ext/cubicasa_ml.py", ["extract", "test"]),
    ],
)
def test_direct_command_gives_the_refusal_receipt_and_leaves_nothing(script, arguments, tmp_path: Path) -> None:
    drawings = tmp_path / "drawings"
    drawings.mkdir()
    (drawings / "a.dxf").write_text("0\nEOF\n", encoding="ascii")
    marker = tmp_path / "marker.txt"

    done = subprocess.run(
        [sys.executable, str(REPO / "tools" / "e2" / script), *(a.format(marker=marker) for a in arguments)],
        cwd=drawings, capture_output=True, text=True, timeout=120,
    )

    schema = json.loads((REPO / "schemas" / "e2_sealed_execution_refusal.v1.schema.json").read_text(encoding="utf-8"))
    assert done.returncode == 2, done.stderr
    assert list(Draft202012Validator(schema).iter_errors(json.loads(done.stdout))) == []
    assert [p.name for p in tmp_path.iterdir()] == ["drawings"]
    assert [p.name for p in drawings.iterdir()] == ["a.dxf"]


def test_no_python_of_this_repository_gives_a_string_to_a_shell() -> None:
    def opens_a_shell(call: ast.Call) -> bool:
        return ast.unparse(call.func) in ("os.system", "os.popen") or any(
            k.arg == "shell" and not (isinstance(k.value, ast.Constant) and not k.value.value) for k in call.keywords)

    found = [f"{path.relative_to(REPO)}:{node.lineno}"
             for folder in ("bench", "lab", "tests", "tools") for path in (REPO / folder).rglob("*.py")
             for node in ast.walk(ast.parse(path.read_text(encoding="utf-8-sig")))
             if isinstance(node, ast.Call) and opens_a_shell(node)]

    assert found == []


@pytest.mark.parametrize(
    ("module", "run_args"),
    [
        (company_pair_intervention, (Path("unused-run"), Path("unused-prereg"))),
        (company_gnn_intervention, (Path("unused-run"), Path("unused-prereg"))),
        (company_gnn_canonical_frame, (Path("unused-run"), Path("unused-prereg"))),
    ],
)
def test_retired_company_runner_refuses_even_without_experiment_id(module, run_args) -> None:
    receipt = module.run({}, *run_args)

    assert receipt["status"] == "BLOCKED"
    assert receipt["reason_code"] == "SEALED_DOWNSTREAM_EXECUTOR_REQUIRED"
    assert receipt["experiment_id"] is None
    assert receipt["input_accessed"] is False


@pytest.mark.parametrize(
    "module",
    [
        company_pair_intervention,
        company_gnn_intervention,
        company_gnn_canonical_frame,
    ],
)
def test_retired_company_cli_does_not_read_missing_spec(
    module,
    tmp_path: Path,
    capsys: pytest.CaptureFixture[str],
) -> None:
    run_dir = tmp_path / "run"
    exit_code = module.main(
        [
            "--spec",
            str(tmp_path / "missing-spec.json"),
            "--run-dir",
            str(run_dir),
            "--prereg",
            str(tmp_path / "missing-prereg.json"),
        ]
    )
    receipt = json.loads(capsys.readouterr().out)

    assert exit_code == 2
    assert receipt["status"] == "BLOCKED"
    assert receipt["experiment_id"] is None
    assert receipt["input_accessed"] is False
    assert not run_dir.exists()
