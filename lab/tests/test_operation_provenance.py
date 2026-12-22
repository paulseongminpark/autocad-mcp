from __future__ import annotations

import pytest

from envelopes import RESULT, ran, refused
from operation_provenance import ENVELOPE_SCHEMA, ExecutionReceiptError, parse_execution_receipt

WRITE = "modify.entity.common"


def test_a_write_that_ran_binds_its_result():
    receipt = parse_execution_receipt(ran(WRITE, {"handle": "7F"}, path="C:/out/result.dwg"))

    assert receipt.outcome_successful
    result = receipt.require_successful_result()
    assert (result.path, result.sha256) == ("C:/out/result.dwg", RESULT)


def test_a_read_needs_no_result():
    receipt = parse_execution_receipt(ran("inspect.database.graph", {}, write_mode="read"))

    assert receipt.outcome_successful
    assert receipt.require_successful_result() is None


def test_an_exported_file_is_hashed_where_it_is(tmp_path):
    exported = tmp_path / "copy.dwg"
    exported.write_bytes(b"AC1032")
    envelope = {**ran("transform.database.save_as", {}), "authorized_native_output_path": str(exported)}

    assert parse_execution_receipt(envelope).result.path == str(exported)
    exported.unlink()
    assert parse_execution_receipt(envelope).failure_codes == ("RESULT_MISSING",)


@pytest.mark.parametrize("changed, code", [
    ({"original_sha256_after": "c" * 64}, "ORIGINAL_CHANGED"),
    ({"original_sha256_after": None}, "ORIGINAL_NOT_OBSERVED"),
    ({"staged_result_sha256": None}, "RESULT_MISSING"),
])
def test_a_run_that_cannot_be_trusted_is_not_bound(changed, code):
    receipt = parse_execution_receipt({**ran(WRITE, {}, path="C:/out/result.dwg"), **changed})

    assert receipt.failure_codes == (code,)
    assert not receipt.outcome_successful
    with pytest.raises(ExecutionReceiptError) as raised:
        receipt.require_successful_result()
    assert raised.value.code == "RESULT_NOT_BOUND"


def test_a_failed_run_is_observed_but_not_successful():
    receipt = parse_execution_receipt(ran(WRITE, None, status="error"))

    assert receipt.provenance_verified
    with pytest.raises(ExecutionReceiptError) as raised:
        receipt.require_successful_result()
    assert raised.value.code == "OUTCOME_NOT_SUCCESSFUL"


def test_a_refusal_before_the_run_is_not_an_execution():
    receipt = parse_execution_receipt(refused(WRITE, "blocked", "no"))

    assert (receipt.executed, receipt.outcome_successful) == (False, False)


@pytest.mark.parametrize("envelope", [
    None,
    {"schema": "something.else", "executed": True, "status": "ok"},
    {"schema": ENVELOPE_SCHEMA, "executed": "yes", "status": "ok"},
    {"schema": ENVELOPE_SCHEMA, "executed": True, "status": None},
    {"schema": ENVELOPE_SCHEMA, "executed": False, "status": "ok"},
])
def test_an_envelope_that_does_not_say_what_happened_is_refused(envelope):
    with pytest.raises(ExecutionReceiptError) as raised:
        parse_execution_receipt(envelope)
    assert raised.value.code == "INVALID_ENVELOPE"
