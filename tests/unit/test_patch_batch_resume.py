from __future__ import annotations

import hashlib
import json
import sys
from pathlib import Path

import pytest

_TOOLS = Path(__file__).resolve().parents[2] / "tools"
if str(_TOOLS) not in sys.path:
    sys.path.insert(0, str(_TOOLS))

import patch_engine  # noqa: E402
import run_job  # noqa: E402

ORIGINAL = b"ORIGINAL"


def _line_ops(count: int, *, y: float = 0.0) -> list[dict]:
    return [{"step_id": "s%d" % i, "operation": "create_line",
             "args": {"start": [float(i), y, 0.0], "end": [float(i), 10.0, 0.0]}}
            for i in range(count)]


def _patch(operations: list[dict]) -> dict:
    return {
        "schema": "ariadne.cad_patch.v1",
        "patch_id": "resume",
        "target_dwg": {"original_path": "input.dwg", "staged_path": "staged_input.dwg"},
        "operations": operations,
        "postconditions": [{"subject": "entity_count", "op": "delta_ge", "value": 0}],
        "policy": {"staged_copy": True, "write_mode": "write_copy"},
    }


class _Router:
    def __init__(self, fail_on: tuple[int, ...] = ()):
        self.fail_on = fail_on
        self.calls = 0

    def __call__(self, staged_dwg, run_dir, job_list_path, *, batch_timeout_ms=0):
        call = self.calls
        self.calls += 1
        if call in self.fail_on:
            return {"envelope": None, "error": "console died", "exit_code": 1}
        entries = json.loads(Path(job_list_path).read_text(encoding="utf-8"))
        for entry in entries:
            Path(entry["result_file"]).write_text(
                json.dumps({"result": {"status": "ok"}}), encoding="utf-8")
        with open(staged_dwg, "ab") as fh:
            fh.write(b"|%s" % ",".join(str(e["index"]) for e in entries).encode())
        envelope = {
            "status": "PASS", "qsave_done": True, "engine_exit_code": 0,
            "results": [{"index": e["index"], "operation": e["operation"], "status": "ok",
                         "error_code": "", "result_file": e["result_file"]}
                        for e in entries],
        }
        Path(run_dir).mkdir(parents=True, exist_ok=True)
        (Path(run_dir) / "write_batch_result.json").write_text(
            json.dumps(envelope), encoding="utf-8")
        return {"envelope": envelope, "error": None, "exit_code": 0}


@pytest.fixture
def lane(tmp_path, monkeypatch):
    dwg = tmp_path / "input.dwg"
    dwg.write_bytes(ORIGINAL)
    out_dir = tmp_path / "out"

    def apply(operations, *, router, dwg_path=dwg, **options):
        monkeypatch.setattr(run_job, "run_router_write_batch", router)
        return patch_engine.apply_staged(
            _patch(operations), str(dwg_path), str(out_dir),
            batch_options=dict({"enabled": True, "max_ops_per_batch": 2}, **options))

    apply.dwg = dwg
    apply.out = out_dir
    return apply


def _tree(root: Path) -> dict[str, str]:
    return {str(p.relative_to(root)): hashlib.sha256(p.read_bytes()).hexdigest()
            for p in sorted(root.rglob("*")) if p.is_file()}


def test_calling_a_finished_patch_again_keeps_the_edited_drawing(lane):
    first = lane(_line_ops(4), router=_Router())
    assert first["status"] == "ok", first.get("reason")
    edited = (lane.out / "staged_output.dwg").read_bytes()
    assert edited == b"ORIGINAL|0,1|2,3"

    router = _Router()
    again = lane(_line_ops(4), router=router)

    assert again["status"] == "ok", again.get("reason")
    assert router.calls == 0
    assert (lane.out / "staged_output.dwg").read_bytes() == edited
    assert (lane.out / "staged_input.dwg").read_bytes() == edited
    assert (lane.out / "staged_pre.dwg").read_bytes() == ORIGINAL
    assert again["original_unchanged"]["unchanged"] is True


def test_a_stopped_patch_continues_on_top_of_its_finished_batches(lane):
    stopped = lane(_line_ops(6), router=_Router(fail_on=(1,)))
    assert stopped["status"] == "partial"

    router = _Router()
    resumed = lane(_line_ops(6), router=router)

    assert resumed["status"] == "ok", resumed.get("reason")
    assert router.calls == 2
    assert (lane.out / "staged_output.dwg").read_bytes() == b"ORIGINAL|0,1|2,3|4,5"
    assert (lane.out / "staged_pre.dwg").read_bytes() == ORIGINAL


def test_a_patch_that_finished_no_batch_starts_from_the_original(lane):
    assert lane(_line_ops(4), router=_Router(fail_on=(0,)))["status"] == "blocked"
    (lane.out / "staged_input.dwg").write_bytes(b"HALF-WRITTEN")

    result = lane(_line_ops(4), router=_Router())

    assert result["status"] == "ok", result.get("reason")
    assert (lane.out / "staged_output.dwg").read_bytes() == b"ORIGINAL|0,1|2,3"


def _change_working_copy(lane):
    (lane.out / "staged_input.dwg").write_bytes(ORIGINAL)
    return {}


def _remove_record_of_finished_batches(lane):
    (lane.out / "apply_batches" / "resume_state.json").rename(
        lane.out / "apply_batches" / "resume_state.moved")
    return {}


def _tear_record_of_finished_batches(lane):
    (lane.out / "apply_batches" / "resume_state.json").write_text("{", encoding="utf-8")
    return {}


def _change_original(lane):
    lane.dwg.write_bytes(b"ANOTHER DRAWING")
    return {}


def _change_finished_operations(lane):
    return {"operations": _line_ops(4, y=5.0)}


def _regroup_batches(lane):
    return {"max_ops_per_batch": 3}


@pytest.mark.parametrize("disturb, reason", [
    (_change_working_copy, "working copy"),
    (_remove_record_of_finished_batches, "resume_state.json"),
    (_tear_record_of_finished_batches, "resume_state.json"),
    (_change_original, "source drawing"),
    (_change_finished_operations, "b000"),
    (_regroup_batches, "b000"),
])
def test_an_out_dir_that_no_longer_matches_is_refused_untouched(lane, disturb, reason):
    assert lane(_line_ops(4), router=_Router())["status"] == "ok"
    call = {"operations": _line_ops(4)}
    call.update(disturb(lane))
    before = _tree(lane.out)

    router = _Router()
    refused = lane(call.pop("operations"), router=router, **call)

    assert refused["status"] == "blocked"
    assert reason in refused["reason"]
    assert router.calls == 0
    assert _tree(lane.out) == before


def test_resume_false_starts_over_from_the_original(lane):
    assert lane(_line_ops(4), router=_Router())["status"] == "ok"

    router = _Router()
    restarted = lane(_line_ops(4, y=5.0), router=router, resume=False)

    assert restarted["status"] == "ok", restarted.get("reason")
    assert router.calls == 2
    assert (lane.out / "staged_output.dwg").read_bytes() == b"ORIGINAL|0,1|2,3"


def test_the_same_patch_object_can_be_applied_twice(lane, monkeypatch):
    hatch = {"step_id": "h", "operation": "append_block_entity", "args": {
        "block_name": "B", "entity": {
            "kind": "hatch", "pattern_name": "H3", "pattern_scale": 1.0,
            "pattern_definitions": [{"angle": 0.0, "base": [0.0, 0.0],
                                     "offset": [0.0, 1.0], "dashes": []}]}}}
    operations = [hatch]
    assert lane(operations, router=_Router())["status"] == "ok"

    router = _Router()
    again = lane(operations, router=router)

    assert again["status"] == "ok", again.get("reason")
    assert router.calls == 0
