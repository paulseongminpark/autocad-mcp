from __future__ import annotations

import sys
from pathlib import Path

import pytest

_TOOLS = Path(__file__).resolve().parents[2] / "tools"
if str(_TOOLS) not in sys.path:
    sys.path.insert(0, str(_TOOLS))

import full_roundtrip_capstone  # noqa: E402
import patch_engine  # noqa: E402
import run_job  # noqa: E402

from tests.unit import fake_router  # noqa: E402

LINE = {"operation": "create_line",
        "args": {"start": [0, 0, 0], "end": [5, 0, 0], "layer": "0"}}
NO_HANDLER = {"operation": "delete_entity", "args": {"handle": "7F"}}
LANES = [pytest.param(None, id="per_op"),
         pytest.param({"enabled": True}, id="batched"),
         pytest.param({"enabled": True, "pre_inspect": "full", "post_inspect": "full"},
                      id="batched_inspected")]


@pytest.fixture
def apply(tmp_path, monkeypatch):
    fake_router.FakeRouter(tmp_path / "home").install(monkeypatch, run_job)
    dwg = fake_router.save(tmp_path / "input.dwg",
                           fake_router.drawing([fake_router.line("7F")]))

    def run(operations, batch, **kwargs):
        return patch_engine.apply_staged(
            fake_router.patch_doc(operations, **kwargs), str(dwg), str(tmp_path / "out"),
            batch_options=batch)

    run.out = tmp_path / "out"
    return run


@pytest.mark.parametrize("batch", LANES)
def test_leaving_out_an_operation_is_partial(apply, batch):
    result = apply([NO_HANDLER, LINE], batch)

    assert result["status"] == "partial"
    assert result["op_count_applied"] == 1
    assert [d["operation"] for d in result["deferred_ops"]] == ["delete_entity"]
    assert "delete_entity" in result["reason"]
    assert len(fake_router.load(apply.out / "staged_output.dwg")["entities"]) == 2


@pytest.mark.parametrize("batch", LANES)
def test_applying_every_operation_is_ok(apply, batch):
    result = apply([LINE, LINE], batch)

    assert result["status"] == "ok", result.get("reason")
    assert "deferred_ops" not in result


def test_capstone_still_tells_drops_from_a_broken_run(apply):
    dropped = apply([NO_HANDLER, LINE], None)
    gate = full_roundtrip_capstone.regen_gate_report(2, dropped)
    assert gate["gate_status"] == "ok_with_drops"
    assert gate["dropped_count"] == 1

    broken = apply([NO_HANDLER, LINE], None,
                   postconditions=[{"subject": "entity_count", "op": "eq", "value": 99}])
    assert full_roundtrip_capstone.regen_gate_report(2, broken)["gate_status"] == "partial"
