from __future__ import annotations

import json
import sys
from pathlib import Path

import pytest

_TOOLS = Path(__file__).resolve().parents[2] / "tools"
if str(_TOOLS) not in sys.path:
    sys.path.insert(0, str(_TOOLS))

import cadctl  # noqa: E402
import patch_engine  # noqa: E402
import run_job  # noqa: E402

from tests.unit import fake_router  # noqa: E402

LINE = {"operation": "create_line",
        "args": {"start": [0, 0, 0], "end": [5, 0, 0], "layer": "0"}}
BAD_HANDLE = {"operation": "set_layer", "args": {"handle": "FFFF", "layer": "0"}}


@pytest.fixture
def router(tmp_path, monkeypatch):
    return fake_router.FakeRouter(tmp_path / "home").install(monkeypatch, run_job)


@pytest.fixture
def dwg(tmp_path):
    return fake_router.save(tmp_path / "input.dwg",
                            fake_router.drawing([fake_router.line("7F")]))


def _steps(out_dir: Path) -> dict:
    journal = json.loads((out_dir / "journal.json").read_text(encoding="utf-8"))
    return {s["step"]: s for s in journal["steps"]}


def test_every_operation_applied_is_ok(router, dwg, tmp_path):
    out = tmp_path / "out"
    result = patch_engine.apply_staged(
        fake_router.patch_doc([LINE, LINE]), str(dwg), str(out))

    assert result["status"] == "ok", result.get("reason")
    assert result["op_count_applied"] == 2
    assert result["entity_count_after"] == 3
    assert "failed_op" not in result


def test_a_failed_operation_stops_the_patch_and_is_named(router, dwg, tmp_path):
    out = tmp_path / "out"
    result = patch_engine.apply_staged(
        fake_router.patch_doc([LINE, BAD_HANDLE, LINE]), str(dwg), str(out))

    assert result["status"] == "partial"
    assert [op["index"] for op in result["applied_ops"]] == [0]
    failed = result["failed_op"]
    assert failed["index"] == 1
    assert failed["operation"] == "set_layer"
    assert failed["error_code"] == "ENTITY_NOT_FOUND"
    assert "FFFF" in failed["reason"]
    assert "FFFF" in result["reason"]
    assert router.operations.count("write.entity.line") == 1

    steps = _steps(out)
    assert steps["apply[0]"]["status"] == "pass"
    assert steps["apply[1]"]["status"] == "fail"
    assert "FFFF" in steps["apply[1]"]["reason"]
    assert "apply[2]" not in steps
    assert "apply" not in steps
    assert result["original_unchanged"]["unchanged"] is True


def test_an_answer_without_native_testimony_is_not_a_success(router, dwg, tmp_path, monkeypatch):
    real = run_job.run_router_cad_job

    def silent(staged_dwg, run_dir, operation, **kwargs):
        answer = real(staged_dwg, run_dir, operation, **kwargs)
        if operation == "write.entity.line":
            answer["execution"] = dict(answer["execution"], native_status=None)
        return answer

    monkeypatch.setattr(run_job, "run_router_cad_job", silent)
    result = patch_engine.apply_staged(
        fake_router.patch_doc([LINE]), str(dwg), str(tmp_path / "out"))

    assert result["status"] == "partial"
    assert result["failed_op"]["index"] == 0


def test_setting_an_anchor_on_an_absent_handle_is_not_ok(router, dwg, tmp_path):
    answer = cadctl.Cad().anchor_set(str(dwg), "FFFF", {"meaning": "wall"},
                                     str(tmp_path / "out"), author_agent="t")

    assert answer["status"] == "partial"
    assert answer["patch_result"]["failed_op"]["error_code"] == "ENTITY_NOT_FOUND"
