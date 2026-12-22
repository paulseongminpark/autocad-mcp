from __future__ import annotations

import json
import sys

import pytest

from places import ROOT
_ROOT = ROOT
import probe_reachability as pr
from envelopes import ran, refused

_REG = _ROOT / "config" / "operations.json"


def _registry_ops():
    return json.loads(_REG.read_text(encoding="utf-8-sig")).get("operations", [])


def _ok_env(created, **result_extra):
    result = {"created": created, "class": "AcDbLine", "handle": "8F8D",
              "layer": "AUTOCAD_MCP_F1_PROBE", "modelspace_entities_after": 376}
    result.update(result_extra)
    return ran("x", result, path=r"C:\stage\result.dwg")


def _error_env(error_code, message):
    result = {"schema": "autocad_mcp.autocad_native_job_result.v1", "engine": "native_objectarx",
              "operation": "x", "status": "error", "error_code": error_code, "error": message}
    return ran("x", result, status="error")


def test_empty_arg_created_true_is_degenerate():
    env = _ok_env(True)
    assert pr.classify_probe_response(env, is_empty_arg=True) == pr.RUNNABLE_BUT_DEGENERATE


def test_valid_arg_created_true_nondegenerate_is_runnable():
    env = _ok_env(True)
    assert pr.classify_probe_response(env, is_empty_arg=False) == pr.RUNNABLE


def test_no_arg_read_op_success_is_runnable_not_degenerate():
    env = _ok_env(None)
    del env["result"]["created"]
    assert pr.classify_probe_response(env, is_empty_arg=True) == pr.RUNNABLE


def test_structured_missing_arg_is_reachable():
    env = _error_env("MISSING_ARG", "write.entity.region requires 'curves':[<handle>,...]")
    assert pr.classify_probe_response(env, is_empty_arg=True) == pr.REACHABLE


def test_other_structured_native_errors_are_reachable():
    for code in ("MISSING_HANDLE", "HANDLE_NOT_FOUND", "NO_WORKING_DATABASE", "READ_DWG_FAILED"):
        env = _error_env(code, "some precondition failed")
        assert pr.classify_probe_response(env, is_empty_arg=True) == pr.REACHABLE, code


def test_operation_not_implemented_error_code():
    env = _error_env("OPERATION_NOT_IMPLEMENTED", "operation 'x' is not implemented in the native module")
    assert pr.classify_probe_response(env, is_empty_arg=True) == pr.OPERATION_NOT_IMPLEMENTED


def test_operation_dispatch_mismatch_is_not_implemented():
    env = _error_env("OPERATION_DISPATCH_MISMATCH", "operation 'x' was admitted but no handler claimed it")
    assert pr.classify_probe_response(env, is_empty_arg=True) == pr.OPERATION_NOT_IMPLEMENTED


def test_original_write_forbidden_is_blocked_by_policy():
    env = _error_env("ORIGINAL_WRITE_FORBIDDEN", "write_original is never permitted")
    assert pr.classify_probe_response(env, is_empty_arg=True) == pr.BLOCKED_BY_POLICY


def test_predispatch_not_found_is_operation_not_implemented():
    env = {"schema": "autocad_mcp.cadctl.run_operation.v1", "operation": "x", "status": "not_found",
           "executed": False, "reason": "operation 'x' is not in the operation registry"}
    assert pr.classify_probe_response(env, is_empty_arg=True) == pr.OPERATION_NOT_IMPLEMENTED


def test_predispatch_blocked_is_blocked_by_policy():
    env = {"schema": "autocad_mcp.cadctl.run_operation.v1", "operation": "x", "status": "blocked",
           "executed": False, "reason": "write_mode 'write_original' is never permitted"}
    assert pr.classify_probe_response(env, is_empty_arg=True) == pr.BLOCKED_BY_POLICY


def _engine_failure(code, reason):
    return {**refused("x", "error", reason), "error_code": code}


def test_timed_out_unavailable_is_attended_only():
    env = _engine_failure("TIMEOUT", "AutoCAD did not answer within 600 s, so its console was closed")
    assert pr.classify_probe_response(env, is_empty_arg=True) == pr.ATTENDED_ONLY


def test_genuinely_unavailable_raises_not_a_fake_class():
    env = _engine_failure("AUTOCAD_NOT_FOUND", "AutoCAD 2027 is not installed")
    with pytest.raises(pr.RuntimeAvailabilityError):
        pr.classify_probe_response(env, is_empty_arg=True)


def test_console_that_died_is_crash():
    env = _engine_failure("CONSOLE_DIED", "Pipe is broken.")
    assert pr.classify_probe_response(env, is_empty_arg=True) == pr.CRASH


@pytest.mark.parametrize(
    "unbound",
    [{"original_sha256_before": None}, {"original_sha256_after": "c" * 64}, {"staged_result_sha256": None}],
)
def test_executed_response_without_bound_canonical_receipt_is_crash(unbound):
    env = {**_ok_env(True), **unbound}

    assert pr.classify_probe_response(env, is_empty_arg=False) == pr.CRASH


def test_unknown_native_error_without_receipt_is_crash_not_reachable():
    env = {
        "schema": "autocad_mcp.cadctl.run_operation.v1",
        "operation": "x",
        "executed": True,
        "status": "error",
        "result": {"error_code": "UNKNOWN_NATIVE_ERROR", "error": "unknown"},
    }

    assert pr.classify_probe_response(env, is_empty_arg=True) == pr.CRASH


def test_bound_error_without_structured_error_code_is_crash_not_reachable():
    env = _error_env("MISSING_ARG", "missing argument")
    env["result"] = {}

    assert pr.classify_probe_response(env, is_empty_arg=True) == pr.CRASH


@pytest.mark.parametrize("status", ["blocked", "not_implemented"])
def test_executed_native_refusal_without_receipt_is_crash(status):
    env = {
        "schema": "autocad_mcp.cadctl.run_operation.v1",
        "operation": "x",
        "executed": True,
        "status": status,
        "result": {},
    }

    assert pr.classify_probe_response(env, is_empty_arg=True) == pr.CRASH


def test_provenance_bound_native_refusal_remains_not_implemented():
    env = ran("x", {}, status="blocked")

    assert (
        pr.classify_probe_response(env, is_empty_arg=True)
        == pr.OPERATION_NOT_IMPLEMENTED
    )


def test_unavailable_without_execution_is_still_infrastructure_not_policy():
    env = _engine_failure("CONSOLE_DID_NOT_START", "the AutoCAD console ended before it was ready")
    with pytest.raises(pr.RuntimeAvailabilityError):
        pr.classify_probe_response(env, is_empty_arg=True)


def test_original_mutation_check_uses_canonical_receipt_not_flat_alias():
    env = _ok_env(True)
    env["status"] = "error"
    env["original_unchanged"] = True
    env["original_sha256_after"] = "c" * 64

    with pytest.raises(pr.OriginalMutatedError):
        pr._check_original_unchanged("x", "valid-arg", env)


def test_probe_crash_marker_is_crash():
    assert pr.classify_probe_response({"_probe_crash": True}, is_empty_arg=True) == pr.CRASH


def test_probe_timeout_marker_is_attended_only():
    assert pr.classify_probe_response({"_probe_timeout": True}, is_empty_arg=False) == pr.ATTENDED_ONLY


def test_classify_requires_a_dict():
    with pytest.raises(ValueError):
        pr.classify_probe_response(None, is_empty_arg=True)


def test_aggregate_valid_runnable_overrides_empty_degenerate():
    payload = {"op_id": "write.entity.arc", "empty_env": _ok_env(True), "valid_env": _ok_env(True)}
    agg = pr.classify_op_result(payload)
    assert agg["class"] == pr.RUNNABLE
    assert agg["empty_arg_probe"]["class"] == pr.RUNNABLE_BUT_DEGENERATE
    assert agg["valid_arg_probe"]["class"] == pr.RUNNABLE
    assert agg["input_validated"] is False


def test_aggregate_no_fixture_falls_back_to_empty_class_reachable():
    payload = {"op_id": "write.entity.region", "empty_env": _error_env("MISSING_ARG", "needs curves"),
               "valid_env": None}
    agg = pr.classify_op_result(payload)
    assert agg["class"] == pr.REACHABLE
    assert agg["valid_arg_probe"] is None
    assert agg["input_validated"] is True


def test_aggregate_degenerate_stands_when_no_fixture_authored():
    payload = {"op_id": "write.entity.solid3d.loft", "empty_env": _ok_env(True), "valid_env": None}
    agg = pr.classify_op_result(payload)
    assert agg["class"] == pr.RUNNABLE_BUT_DEGENERATE
    assert agg["input_validated"] is False


def test_aggregate_original_mutated_raises_and_does_not_classify():
    payload = {"op_id": "write.entity.arc", "_original_mutated": True, "error": "sha changed"}
    with pytest.raises(pr.OriginalMutatedError):
        pr.classify_op_result(payload)


def test_aggregate_crash_and_timeout_markers_short_circuit():
    assert pr.classify_op_result({"_probe_crash": True})["class"] == pr.CRASH
    assert pr.classify_op_result({"_probe_timeout": True, "timeout_sec": 120})["class"] == pr.ATTENDED_ONLY


def test_policy_preclassify_write_original_only_is_blocked():
    op = {"id": "doc.hypothetical_saveover", "status": "implemented",
          "write_mode": "write_original"}
    assert pr.policy_preclassify(op) == pr.BLOCKED_BY_POLICY


def test_policy_preclassify_not_implemented_status():
    op = {"id": "some.blocked.op", "status": "blocked"}
    assert pr.policy_preclassify(op) == pr.OPERATION_NOT_IMPLEMENTED


def test_policy_preclassify_none_when_a_live_probe_is_needed():
    op = {"id": "write.entity.line", "status": "implemented",
          "write_mode": "write_copy"}
    assert pr.policy_preclassify(op) is None


def test_v2_a4_required_ops_exist_and_are_implemented():
    ops_by_id = {(o.get("id") or o.get("operation")): o for o in _registry_ops()}
    for op_id in pr.V2_A4_REQUIRED_OPS:
        assert op_id in ops_by_id, f"{op_id} missing from the registry"
        assert ops_by_id[op_id]["status"] == "implemented", f"{op_id} is not status=='implemented'"


def test_v2_a4_required_ops_all_have_an_authored_fixture():
    for op_id in pr.V2_A4_REQUIRED_OPS:
        assert op_id in pr.FIXTURES, f"{op_id} has no authored valid-arg fixture"
        assert pr.FIXTURES[op_id]["args"], f"{op_id} fixture args must be non-empty"


def test_load_operations_keeps_only_the_asked_status():
    every = pr.load_operations(status=None)
    ready = pr.load_operations()
    assert ready == [op for op in every if op["status"] == "implemented"]
    assert 0 < len(ready) < len(every)


def test_spawn_worker_normal_exit_returns_parsed_json(tmp_path):
    result_path = tmp_path / "probe_result.json"
    payload = {"ok": True}
    write_expr = (
        "import json,sys; "
        f"json.dump({payload!r}, open(r'{result_path}', 'w'))"
    )
    cmd = [sys.executable, "-c", write_expr]
    out = pr._spawn_worker(cmd, cwd=str(tmp_path), timeout_sec=30, result_path=result_path)
    assert out == payload


def test_spawn_worker_nonzero_exit_is_probe_crash(tmp_path):
    result_path = tmp_path / "probe_result.json"
    cmd = [sys.executable, "-c", "import sys; sys.exit(7)"]
    out = pr._spawn_worker(cmd, cwd=str(tmp_path), timeout_sec=30, result_path=result_path)
    assert out["_probe_crash"] is True
    assert out["exit_code"] == 7


def test_spawn_worker_timeout_is_probe_timeout(tmp_path):
    result_path = tmp_path / "probe_result.json"
    cmd = [sys.executable, "-c", "import time; time.sleep(30)"]
    out = pr._spawn_worker(cmd, cwd=str(tmp_path), timeout_sec=0.5, result_path=result_path)
    assert out["_probe_timeout"] is True


def test_spawn_worker_original_mutated_exit_code_is_flagged(tmp_path):
    result_path = tmp_path / "probe_result.json"
    write_expr = (
        "import json,sys; "
        f"json.dump({{'op_id': 'x'}}, open(r'{result_path}', 'w')); "
        f"sys.exit({pr.EXIT_ORIGINAL_MUTATED})"
    )
    cmd = [sys.executable, "-c", write_expr]
    out = pr._spawn_worker(cmd, cwd=str(tmp_path), timeout_sec=30, result_path=result_path)
    assert out["_original_mutated"] is True
    assert out["op_id"] == "x"


def test_write_jsonl_round_trips(tmp_path):
    rows = [{"a": 1}, {"b": "한글"}]
    out_path = tmp_path / "m.jsonl"
    pr.write_jsonl(rows, out_path)
    lines = out_path.read_text(encoding="utf-8").splitlines()
    assert [json.loads(l) for l in lines] == rows
