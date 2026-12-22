#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""Unit tests for tools/patch_batch_executor.py + apply_staged batch wiring (#39).

WHY: the batch executor is the only lane that can apply 100s-1000s of write ops
(one accoreconsole session per batch instead of one process per op). These
tests pin, with an injected runner and no native host:
  * plan integration (order preserved, exact index cover, max size honored),
  * job-doc envelope shape (v2, write_copy, staged policy),
  * per-op journal granularity via step_cb,
  * resume-skip ONLY for fully-persisted batches (PASS + qsave_done),
  * truthful stop semantics for half-persisted / unsaved / no-envelope batches
    (no-fake-success: a half-persisted batch is NEVER auto-re-run),
  * apply_staged batch_options wiring (legacy per-op lane untouched by default).
"""
from __future__ import annotations

import json
import sys
from pathlib import Path

import pytest

_ROOT = Path(__file__).resolve().parents[2]
_TOOLS = _ROOT / "tools"
if str(_TOOLS) not in sys.path:
    sys.path.insert(0, str(_TOOLS))

import patch_batch_executor as pbe  # noqa: E402
import patch_engine  # noqa: E402


def _records(n: int):
    return [{"index": i, "step_id": "s%d" % i, "patch_op": "create_line",
             "native_op": "write.entity.line",
             "args": {"start": [i, 0, 0], "end": [i, 10, 0]}}
            for i in range(n)]


def _staged(tmp_path) -> str:
    dwg = tmp_path / "staged.dwg"
    if not dwg.exists():
        dwg.write_bytes(b"STAGED")
    return str(dwg)


def _pass_envelope(job_list_path: str):
    entries = json.loads(Path(job_list_path).read_text(encoding="utf-8"))
    return {
        "schema": "ariadne.autocad_native_write_batch.v1",
        "status": "PASS", "qsave_done": True, "engine_exit_code": 0,
        "ops_total": len(entries), "ops_ok": len(entries),
        "results": [{"index": e["index"], "operation": e["operation"],
                     "status": "ok", "engine": "native_objectarx",
                     "error_code": "", "result_file": e["result_file"]}
                    for e in entries],
    }


def _runner(script):
    """script: callable(batch_no, job_list_entries) -> envelope|None."""
    calls = []

    def run_batch(staged_dwg, run_dir, job_list_path, *, batch_timeout_ms=0):
        calls.append({"staged_dwg": staged_dwg, "run_dir": run_dir,
                      "job_list_path": job_list_path})
        env = script(len(calls) - 1, job_list_path)
        if env is not None:
            Path(run_dir).mkdir(parents=True, exist_ok=True)
            (Path(run_dir) / "write_batch_result.json").write_text(
                json.dumps(env), encoding="utf-8")
        return {"envelope": env, "error": None if env else "runner produced no envelope",
                "exit_code": 0 if env else 1}

    run_batch.calls = calls
    return run_batch


# --------------------------------------------------------------------------- #
# planning + job docs
# --------------------------------------------------------------------------- #

def test_plan_preserves_order_and_covers_every_index():
    recs = _records(23)
    plan = pbe.plan_write_batches(recs, max_ops_per_batch=10)
    assert plan["validation_errors"] == []
    flat = [i for b in plan["batches"] for i in b["op_indices"]]
    assert flat == list(range(23))
    assert all(b["op_count"] <= 10 for b in plan["batches"])
    assert plan["totals"]["op_count"] == 23


def test_default_plan_is_one_session_for_independent_ops():
    # No cap by default: the old fixed 500 split a 12,397-line patch into 25
    # AutoCAD start/open/_QSAVE sessions (2026-09-28).
    plan = pbe.plan_write_batches(_records(1203))
    assert plan["validation_errors"] == []
    assert plan["totals"]["batch_count"] == 1
    assert plan["batches"][0]["op_count"] == 1203


def test_default_execute_runs_one_session(tmp_path):
    run = _runner(lambda n, jl: _pass_envelope(jl))
    out = pbe.execute_write_batches(_records(1203), str(tmp_path / "staged.dwg"),
                                    str(tmp_path / "batches"), run_batch=run)
    assert out["status"] == "ok" and out["ops_ok"] == 1203
    assert len(run.calls) == 1


def test_write_batch_timeout_follows_job_count(tmp_path):
    import run_job
    jl = tmp_path / "job_list.json"
    jl.write_text(json.dumps([{}] * 12397), encoding="utf-8")
    # router auto rule 120 s + 0.5 s/job = 6318.5 s, plus 600 s margin
    assert run_job._write_batch_timeout_s(str(jl)) == 6918
    jl.write_text(json.dumps([{}] * 10), encoding="utf-8")
    assert run_job._write_batch_timeout_s(str(jl)) == 3600  # floor = old fixed value
    assert run_job._write_batch_timeout_s(str(jl), batch_timeout_ms=7_200_000) == 7800


def test_job_doc_is_v2_write_copy_staged():
    doc = pbe.build_native_job_doc("write.entity.line",
                                   {"start": [0, 0, 0], "end": [1, 1, 0]})
    assert doc["schema"] == "ariadne.autocad_sdk_job.v2"
    assert doc["operation"] == "write.entity.line"
    assert doc["write_mode"] == "write_copy"
    assert doc["policy"]["require_staged_copy"] is True
    assert isinstance(doc["args"], dict)


# --------------------------------------------------------------------------- #
# execution: success / journal granularity / artifacts
# --------------------------------------------------------------------------- #

def test_execute_ok_emits_per_op_steps_and_artifacts(tmp_path):
    recs = _records(7)
    steps = []
    run = _runner(lambda n, jl: _pass_envelope(jl))
    out = pbe.execute_write_batches(recs, str(tmp_path / "staged.dwg"),
                                    str(tmp_path / "batches"),
                                    max_ops_per_batch=3, run_batch=run,
                                    step_cb=steps.append)
    assert out["status"] == "ok"
    assert out["ops_ok"] == 7 and out["ops_total"] == 7
    assert len(run.calls) == 3  # ceil(7/3)
    op_steps = [s for s in steps if ".op[" in s["step"]]
    assert len(op_steps) == 7  # journal stays op-granular
    assert all(s["status"] == "ok" for s in op_steps)
    assert (tmp_path / "batches" / "batch_plan.json").is_file()
    assert (tmp_path / "batches" / "batch_execution.json").is_file()
    # every job doc exists on disk before its batch ran
    b0_jobs = list((tmp_path / "batches" / "b000" / "jobs").glob("*.json"))
    assert len(b0_jobs) == 3


def test_execute_resume_skips_only_fully_persisted_batches(tmp_path):
    recs = _records(6)
    # first run: batch 0 PASS, batch 1 dies with no envelope
    run1 = _runner(lambda n, jl: _pass_envelope(jl) if n == 0 else None)
    out1 = pbe.execute_write_batches(recs, _staged(tmp_path), str(tmp_path / "b"),
                                     max_ops_per_batch=3, run_batch=run1)
    assert out1["status"] == "partial"
    assert out1["stopped_at_batch"] == "b001"
    # resume: batch 0 must be skipped, batch 1 re-run
    run2 = _runner(lambda n, jl: _pass_envelope(jl))
    out2 = pbe.execute_write_batches(recs, _staged(tmp_path), str(tmp_path / "b"),
                                     max_ops_per_batch=3, run_batch=run2)
    assert out2["status"] == "ok"
    assert len(run2.calls) == 1  # only the failed batch re-ran
    assert out2["batches"][0]["status"] == "skipped_resume"


def test_execute_half_persisted_batch_stops_and_never_retries(tmp_path):
    recs = _records(4)

    def script(n, jl):
        env = _pass_envelope(jl)
        env["results"][1]["status"] = "error"
        env["results"][1]["error_code"] = "ELOCKED"
        env["status"] = "PARTIAL"  # qsave_done stays True: half-persisted
        return env

    out = pbe.execute_write_batches(recs, "staged.dwg", str(tmp_path / "b"),
                                    max_ops_per_batch=10, run_batch=_runner(script))
    assert out["status"] == "partial"
    assert "half-persisted" in out["reason"]
    # resume must NOT skip it (status != PASS) and must not silently re-run:
    # the executor re-encounters the same PARTIAL envelope truthfully.
    out2 = pbe.execute_write_batches(recs, "staged.dwg", str(tmp_path / "b"),
                                     max_ops_per_batch=10, run_batch=_runner(script))
    assert out2["status"] == "partial"


def test_execute_unsaved_batch_reports_safe_to_rerun(tmp_path):
    recs = _records(3)

    def script(n, jl):
        env = _pass_envelope(jl)
        env["qsave_done"] = False
        env["status"] = "PARTIAL"
        return env

    out = pbe.execute_write_batches(recs, "staged.dwg", str(tmp_path / "b"),
                                    max_ops_per_batch=10, run_batch=_runner(script))
    assert out["status"] == "partial"
    assert "safe to re-run" in out["reason"]


def test_execute_no_records_is_blocked(tmp_path):
    out = pbe.execute_write_batches([], "staged.dwg", str(tmp_path / "b"))
    assert out["status"] == "blocked"


# --------------------------------------------------------------------------- #
# #47 injection points: pre_batch_cb (transform/refuse) + op_result_cb (harvest)
# --------------------------------------------------------------------------- #

def test_pre_batch_cb_transforms_recs_before_job_docs(tmp_path):
    recs = _records(4)
    seen = []

    def pre_batch(batch_recs, batch_id, batch_dir):
        seen.append({"batch_id": batch_id,
                     "indices": [r["index"] for r in batch_recs]})
        return [dict(r, args=dict(r["args"], end=[123.0, 456.0, 0.0]))
                for r in batch_recs], None

    run = _runner(lambda n, jl: _pass_envelope(jl))
    out = pbe.execute_write_batches(recs, "staged.dwg", str(tmp_path / "b"),
                                    max_ops_per_batch=2, run_batch=run,
                                    pre_batch_cb=pre_batch)
    assert out["status"] == "ok"
    assert [s["batch_id"] for s in seen] == ["b000", "b001"]
    job_paths = list((tmp_path / "b" / "b000" / "jobs").glob("*.json"))
    assert job_paths
    for job_path in job_paths:
        job = json.loads(job_path.read_text(encoding="utf-8"))
        assert job["args"]["end"] == [123.0, 456.0, 0.0]


def test_pre_batch_cb_refusal_stops_truthfully(tmp_path):
    recs = _records(4)

    def pre_batch(batch_recs, batch_id, batch_dir):
        if batch_id == "b001":
            return batch_recs, "REFUSED: ledger incomplete"
        return batch_recs, None

    run = _runner(lambda n, jl: _pass_envelope(jl))
    out = pbe.execute_write_batches(recs, "staged.dwg", str(tmp_path / "b"),
                                    max_ops_per_batch=2, run_batch=run,
                                    pre_batch_cb=pre_batch)
    assert out["status"] == "partial"  # batch 0 DID persist
    assert out["stopped_at_batch"] == "b001"
    assert "REFUSED" in out["reason"]
    assert len(run.calls) == 1  # only batch 0 ran
    # nothing from the refused batch was written as a job doc
    assert not list((tmp_path / "b" / "b001" / "jobs").glob("*.json"))


def test_op_result_cb_fires_live_and_replays_on_resume_skip(tmp_path):
    recs = _records(4)
    live = []
    run1 = _runner(lambda n, jl: _pass_envelope(jl))
    out1 = pbe.execute_write_batches(
        recs, _staged(tmp_path), str(tmp_path / "b"),
        max_ops_per_batch=2, run_batch=run1,
        op_result_cb=lambda rec, r: live.append(
            (rec["index"], r["status"], bool(r["result_file"]))))
    assert out1["status"] == "ok"
    assert live == [(0, "ok", True), (1, "ok", True),
                    (2, "ok", True), (3, "ok", True)]

    # resume: every batch is skipped, yet the harvest replays from the
    # persisted envelopes so a downstream consumer (handle ledger) still
    # sees every op (#47).
    replay = []
    run2 = _runner(lambda n, jl: pytest.fail(
        "all batches complete; nothing may re-run on resume"))
    out2 = pbe.execute_write_batches(
        recs, _staged(tmp_path), str(tmp_path / "b"),
        max_ops_per_batch=2, run_batch=run2,
        op_result_cb=lambda rec, r: replay.append(
            (rec["index"], r["status"], bool(r["result_file"]))))
    assert out2["status"] == "ok"
    assert replay == live


# --------------------------------------------------------------------------- #
# apply_staged wiring
# --------------------------------------------------------------------------- #

def test_normalize_batch_options_defaults():
    cfg = patch_engine._normalize_batch_options(None)
    assert cfg["enabled"] is False
    cfg = patch_engine._normalize_batch_options(
        {"enabled": True, "max_ops_per_batch": 250, "pre_inspect": "full",
         "post_inspect": "bogus", "batch_timeout_ms": 12000})
    assert cfg["enabled"] is True
    assert cfg["max_ops_per_batch"] == 250
    assert cfg["pre_inspect"] == "full"
    assert cfg["post_inspect"] == "skip"  # bogus value falls back
    assert cfg["batch_timeout_ms"] == 12000


def test_apply_staged_batch_lane_ok_with_skipped_inspects(tmp_path, monkeypatch):
    dwg = tmp_path / "input.dwg"
    dwg.write_bytes(b"FAKE-DWG-BYTES")
    out_dir = tmp_path / "out"

    def fake_execute(applied_records, staged_dwg, batches_dir, **kwargs):
        # mimic in-place mutation of the staged copy
        Path(staged_dwg).write_bytes(b"FAKE-DWG-BYTES-MUTATED")
        for rec in applied_records:
            kwargs.get("step_cb", lambda r: None)(
                {"step": "apply_batch[b000].op[%d]" % rec["index"], "status": "ok"})
        return {"schema": pbe.SCHEMA, "status": "ok", "plan": {}, "batches": [],
                "ops_total": len(applied_records), "ops_ok": len(applied_records)}

    monkeypatch.setattr(pbe, "execute_write_batches", fake_execute)

    patch = patch_engine._sample_patch()
    patch["operations"] = [
        {"step_id": "s1", "operation": "create_line",
         "args": {"start": [0, 0, 0], "end": [100, 0, 0], "layer": "0"}},
        {"step_id": "s2", "operation": "create_circle",
         "args": {"center": [5, 5, 0], "radius": 2.5, "layer": "0"}},
    ]
    env = patch_engine.apply_staged(patch, str(dwg), str(out_dir),
                                    batch_options={"enabled": True})
    assert env["status"] == "ok", env.get("reason")
    assert env["original_unchanged"]["unchanged"] is True
    assert env["batch"]["ops_ok"] == 2
    assert env["inspects"] == {"pre": "skip", "post": "skip"}
    assert (out_dir / "staged_pre.dwg").read_bytes() == b"FAKE-DWG-BYTES"
    assert (out_dir / "staged_output.dwg").read_bytes() == b"FAKE-DWG-BYTES-MUTATED"
    journal = json.loads((out_dir / "journal.json").read_text(encoding="utf-8"))
    names = [s["step"] for s in journal["steps"]]
    assert "batch_mode" in names
    assert any(n == "pre_inspect" for n in names)  # skipped but journaled
    steps_by_name = {s["step"]: s for s in journal["steps"]}
    assert steps_by_name["pre_inspect"]["status"] == "skipped_by_option"
    assert steps_by_name["post_inspect"]["status"] == "skipped_by_option"


def test_apply_staged_batch_lane_partial_propagates(tmp_path, monkeypatch):
    dwg = tmp_path / "input.dwg"
    dwg.write_bytes(b"FAKE")
    monkeypatch.setattr(
        pbe, "execute_write_batches",
        lambda *a, **k: {"schema": pbe.SCHEMA, "status": "partial", "plan": {},
                         "batches": [], "ops_total": 2, "ops_ok": 1,
                         "stopped_at_batch": "b000", "reason": "boom"})
    patch = patch_engine._sample_patch()
    patch["operations"] = [
        {"step_id": "s1", "operation": "create_line",
         "args": {"start": [0, 0, 0], "end": [1, 0, 0], "layer": "0"}},
    ]
    env = patch_engine.apply_staged(patch, str(dwg), str(tmp_path / "out"),
                                    batch_options={"enabled": True})
    assert env["status"] == "partial"
    assert env["reason"] == "boom"
    assert env["batch"]["stopped_at_batch"] == "b000"


def test_apply_staged_without_batch_options_never_touches_executor(tmp_path, monkeypatch):
    # legacy lane must not import/call the executor at all
    called = {"n": 0}

    def boom(*a, **k):
        called["n"] += 1
        raise AssertionError("batch executor must not be called in legacy lane")

    monkeypatch.setattr(pbe, "execute_write_batches", boom)
    dwg = tmp_path / "input.dwg"
    dwg.write_bytes(b"FAKE")
    patch = patch_engine._sample_patch()
    patch["operations"] = [
        {"step_id": "s1", "operation": "create_line",
         "args": {"start": [0, 0, 0], "end": [1, 0, 0], "layer": "0"}},
    ]
    # the legacy lane will fail later at pre-inspect (no native host in unit
    # tests) -- what matters here is that the executor was never invoked.
    env = patch_engine.apply_staged(patch, str(dwg), str(tmp_path / "out"))
    assert called["n"] == 0
    assert env["status"] in ("partial", "unavailable", "not_implemented", "blocked")
