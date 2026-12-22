from __future__ import annotations

import json

import pytest

from tests.unit.no_cad_router import Router
from tests.unit.test_autocad_router_provenance_contract import CORE_FACT_KEYS


@pytest.fixture
def router(tmp_path):
    return Router(tmp_path)


def _refusal(answer):
    assert answer["schema"] == "ariadne.autocad_router_run.v2"
    assert answer["status"] == "ROUTE_NONZERO"
    execution = answer["execution"]
    output = execution["engine_output"]
    assert CORE_FACT_KEYS <= output.keys()
    assert output["executed"] is False
    assert output["save_command_issued"] is False
    assert output["engine_exit_code"] == execution["engine_exit_code"] < 0
    return output


@pytest.mark.parametrize("host", ["auto", "full_autocad"])
def test_an_operation_the_registry_does_not_know_is_refused(router, host):
    output = _refusal(router("run", "-Operation", "no.such.op", "-HostMode", host))

    assert output["status"] == "OPERATION_UNKNOWN"
    assert output["operation"] == "no.such.op"
    assert "no.such.op" in output["detail"]
    assert not router.launched
    assert router.left_behind == []


def test_an_unknown_operation_inside_a_job_file_is_refused(router):
    job = router.write("job.json", json.dumps({"operation": "no.such.op"}))

    output = _refusal(router("run", "-JobPath", job))

    assert output["status"] == "OPERATION_UNKNOWN"
    assert output["operation"] == "no.such.op"
    assert not router.launched


@pytest.mark.parametrize("text", [
    "not json {", "", "null", "[]", "{}", '{"operation": ""}', '{"operation": 7}',
    '{"operation": ["managed.contract"]}',
])
def test_a_job_file_without_a_readable_operation_is_refused(router, text):
    job = router.write("job.json", text)

    output = _refusal(router("run", "-JobPath", job))

    assert output["status"] == "JOB_INVALID"
    assert output["operation"] is None
    assert job in output["detail"]
    assert not router.launched
    assert router.left_behind == []


def test_a_job_file_with_a_known_operation_still_runs(router):
    job = router.write("job.json", json.dumps({"operation": "managed.contract"}))

    output = router("run", "-JobPath", job)["execution"]["engine_output"]

    assert output["executed"] is True
    assert output["operation"] == "managed.contract"
    assert router.launched
