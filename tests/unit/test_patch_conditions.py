from __future__ import annotations

import json
import sys
from pathlib import Path

import pytest

_TOOLS = Path(__file__).resolve().parents[2] / "tools"
if str(_TOOLS) not in sys.path:
    sys.path.insert(0, str(_TOOLS))

import ir_to_patch  # noqa: E402
import patch_engine  # noqa: E402
import run_job  # noqa: E402
import validator  # noqa: E402

from tests.unit import fake_router  # noqa: E402

LINE = {"operation": "create_line",
        "args": {"start": [0, 0, 0], "end": [5, 0, 0], "layer": "0"}}
NEW_LAYER = {"operation": "create_layer", "args": {"name": "DIM", "color_index": 3}}


def _cond(subject, op, value=None):
    condition = {"subject": subject, "op": op}
    if value is not None:
        condition["value"] = value
    return condition


@pytest.fixture
def router(tmp_path, monkeypatch):
    return fake_router.FakeRouter(tmp_path / "home").install(monkeypatch, run_job)


@pytest.fixture
def apply(router, tmp_path):
    graph = fake_router.drawing([fake_router.line("7F"), fake_router.line("80")],
                                layers=("0", "A-WALL"), text_styles=("Standard",),
                                block_table_records=("*Model_Space", "DOOR"))
    graph["block_definitions"] = [{"name": "DOOR", "handle": "B1", "def_entities": []}]
    dwg = fake_router.save(tmp_path / "input.dwg", graph)
    out = tmp_path / "out"

    def run(operations, **kwargs):
        batch = kwargs.pop("batch", None)
        return patch_engine.apply_staged(
            fake_router.patch_doc(operations, **kwargs), str(dwg), str(out),
            batch_options=dict({"enabled": True}, **batch) if batch is not None else None)

    run.out = out
    return run


LANES = [pytest.param(None, id="per_op"),
         pytest.param({"pre_inspect": "full", "post_inspect": "full"}, id="batched")]


@pytest.mark.parametrize("batch", LANES)
@pytest.mark.parametrize("condition", [
    _cond("entity_count", "eq", 2),
    _cond("entity_count", "ne", 3),
    _cond("entity_count", "gt", 1),
    _cond("entity_count", "ge", 2),
    _cond("entity_count", "lt", 3),
    _cond("entity_count", "le", 2),
    _cond("entity_count", "exists"),
    _cond("entity_count_by_type.LINE", "eq", 2),
    _cond("entity_count_by_type.CIRCLE", "not_exists"),
    _cond("block_count", "eq", 1),
    _cond("layer_exists", "exists", "a-wall"),
    _cond("layer_exists", "not_exists", "DIM"),
    _cond("textstyle_exists", "exists", "Standard"),
    _cond("block_exists", "exists", "DOOR"),
    _cond("handle_exists", "exists", "7f"),
    _cond("handle_exists", "exists", "B1"),
    _cond("handle_exists", "not_exists", "FFFF"),
])
def test_a_precondition_that_holds_lets_the_patch_run(apply, batch, condition):
    result = apply([LINE], preconditions=[condition], batch=batch)

    assert result["status"] == "ok", result.get("reason")
    assert result["conditions"]["preconditions"][0]["status"] == "pass"


@pytest.mark.parametrize("batch", LANES)
@pytest.mark.parametrize("condition, expected, actual", [
    (_cond("entity_count", "eq", 99), 99, 2),
    (_cond("entity_count_by_type.CIRCLE", "ge", 1), 1, 0),
    (_cond("block_count", "gt", 1), 1, 1),
    (_cond("layer_exists", "exists", "DIM"), True, False),
    (_cond("handle_exists", "not_exists", "7F"), False, True),
])
def test_a_precondition_that_fails_blocks_before_anything_is_applied(
        apply, router, batch, condition, expected, actual):
    result = apply([LINE], preconditions=[condition], batch=batch)

    assert result["status"] == "blocked"
    record = result["conditions"]["preconditions"][0]
    assert (record["status"], record["expected"], record["actual"]) == ("fail", expected, actual)
    assert condition["subject"] in result["reason"]
    assert "write.entity.line" not in router.operations
    assert not (apply.out / "staged_output.dwg").exists()


@pytest.mark.parametrize("batch", LANES)
@pytest.mark.parametrize("condition", [
    _cond("entity_count", "eq", 3),
    _cond("entity_count", "delta_eq", 1),
    _cond("entity_count", "delta_ge", 1),
    _cond("entity_count_by_type.LINE", "delta_eq", 1),
    _cond("block_count", "delta_eq", 0),
    _cond("layer_exists", "exists", "DIM"),
])
def test_postconditions_that_hold_are_ok(apply, batch, condition):
    result = apply([LINE, NEW_LAYER], postconditions=[condition], batch=batch)

    assert result["status"] == "ok", result.get("reason")
    assert result["conditions"]["postconditions"][0]["status"] == "pass"
    assert result["validation_status"] == "pass"


@pytest.mark.parametrize("batch", LANES)
@pytest.mark.parametrize("condition, expected, actual", [
    (_cond("entity_count", "eq", 99), 99, 3),
    (_cond("entity_count", "delta_eq", 2), 2, 1),
    (_cond("entity_count", "delta_ge", 5), 5, 1),
    (_cond("layer_exists", "exists", "NOPE"), True, False),
])
def test_a_postcondition_that_fails_is_partial_and_fails_validation(
        apply, batch, condition, expected, actual):
    result = apply([LINE], postconditions=[_cond("entity_count", "exists"), condition],
                   batch=batch)

    assert result["status"] == "partial"
    assert result["validation_status"] == "fail"
    held, broken = result["conditions"]["postconditions"]
    assert held["status"] == "pass"
    assert (broken["status"], broken["expected"], broken["actual"]) == ("fail", expected, actual)
    assert condition["subject"] in result["reason"]
    again = validator.validate_target(run_dir=str(apply.out),
                                      ir_path=str(apply.out / "post" / "dwg_graph_ir.json"))
    assert again["status"] == "fail"


@pytest.mark.parametrize("batch", LANES)
@pytest.mark.parametrize("phase, condition", [
    ("preconditions", _cond("moon_phase", "eq", 1)),
    ("postconditions", _cond("moon_phase", "exists", "x")),
    ("preconditions", _cond("entity_count", "delta_eq", 1)),
    ("postconditions", _cond("entity_count", "eq")),
    ("postconditions", _cond("entity_count", "eq", "three")),
    ("postconditions", _cond("entity_count_by_type.", "eq", 1)),
    ("postconditions", _cond("layer_exists", "eq", "0")),
    ("postconditions", _cond("layer_exists", "exists")),
    ("postconditions", _cond("view_exists", "exists", "V1")),
])
def test_a_condition_that_cannot_be_computed_is_refused(apply, router, batch, phase, condition):
    result = apply([LINE], batch=batch, **{phase: [condition]})

    assert result["status"] == "blocked"
    assert condition["subject"] in result["reason"]
    assert "write.entity.line" not in router.operations


def test_skipping_inspect_reports_what_was_not_evaluated(apply):
    result = apply([LINE], batch={}, preconditions=[_cond("entity_count", "eq", 99)],
                   postconditions=[_cond("entity_count", "eq", 3)])

    assert result["status"] == "ok", result.get("reason")
    for phase in ("preconditions", "postconditions"):
        record, = result["conditions"][phase]
        assert record["status"] == "not_evaluated"
        assert record["reason"]


def test_a_batch_with_one_inspect_evaluates_what_that_inspect_allows(apply):
    result = apply([LINE], batch={"post_inspect": "full"},
                   postconditions=[_cond("entity_count", "eq", 3),
                                   _cond("entity_count", "delta_eq", 1)])

    assert result["status"] == "ok", result.get("reason")
    absolute, delta = result["conditions"]["postconditions"]
    assert absolute["status"] == "pass"
    assert delta["status"] == "not_evaluated"
    report = json.loads((apply.out / "validation_report.json").read_text(encoding="utf-8"))
    gate, = [g for g in report["gates"] if g["id"] == "postconditions_met"]
    assert gate["status"] == "skipped"
    assert "delta_eq" in gate["message"]


def test_dry_run_refuses_a_condition_apply_would_refuse():
    plan = patch_engine.dry_run_plan(
        fake_router.patch_doc([LINE], preconditions=[_cond("moon_phase", "eq", 1)]))

    assert plan["status"] == "rejected"
    assert any("moon_phase" in note for note in plan["notes"])


def test_a_rebuild_of_block_definitions_only_does_not_promise_an_entity():
    source = {"entities": [], "block_definitions": [
        {"name": "DOOR", "handle": "B1", "origin": [0.0, 0.0, 0.0], "def_entities": []}]}
    target = {"staged_path": "staged.dwg", "original_path": "input.dwg"}

    only_blocks, _ = ir_to_patch.build_patch_from_ir(source, target, "p")
    assert only_blocks["operations"]
    assert only_blocks["postconditions"] == [
        {"subject": "entity_count", "op": "delta_ge", "value": 0}]

    source["entities"] = [{"handle": "7F", "layer": "0", "geometry": {
        "kind": "line", "start": [0.0, 0.0, 0.0], "end": [1.0, 0.0, 0.0]}}]
    with_line, _ = ir_to_patch.build_patch_from_ir(source, target, "p")
    assert with_line["postconditions"][0]["value"] == 1
