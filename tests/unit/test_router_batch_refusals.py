from __future__ import annotations

import pytest

from tests.unit.no_cad_router import SHELLS, Router

BATCHES = [("run-native-batch", "-OpListPath"),
           ("run-native-write-batch", "-JobListPath")]


@pytest.fixture
def router(tmp_path):
    return Router(tmp_path)


@pytest.mark.parametrize("shell", SHELLS)
@pytest.mark.parametrize("action, option", BATCHES)
@pytest.mark.parametrize("text", ["[]", "null", "[null]", '[""]', "", "not json {"])
def test_a_batch_with_nothing_to_run_is_an_error(router, shell, action, option, text):
    router.shell = shell
    listing = router.write("list.json", text)

    answer = router(action, option, listing)

    assert answer["status"] == "ERROR"
    assert listing in answer["detail"]
    assert not router.launched
    assert router.left_behind == []
