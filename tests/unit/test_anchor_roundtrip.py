from __future__ import annotations

import sys
from pathlib import Path

import pytest

_TOOLS = Path(__file__).resolve().parents[2] / "tools"
if str(_TOOLS) not in sys.path:
    sys.path.insert(0, str(_TOOLS))

import cadctl  # noqa: E402
import entity_identity  # noqa: E402
import op_roundtrip_probe  # noqa: E402
import run_job  # noqa: E402
import semantic_anchor  # noqa: E402

from tests.unit import fake_router  # noqa: E402

BODY = {"meaning": "외벽", "note": "x" * 700}


@pytest.fixture
def anchored(tmp_path, monkeypatch):
    fake_router.FakeRouter(tmp_path / "home").install(monkeypatch, run_job)
    dwg = fake_router.save(tmp_path / "input.dwg", fake_router.drawing(
        [fake_router.line("7F"), fake_router.line("80")]))
    cad = cadctl.Cad()
    answer = cad.anchor_set(str(dwg), "7F", BODY, str(tmp_path / "set"),
                            author_agent="t", tags=["wall"])
    return cad, answer["patch_result"], tmp_path


def test_an_anchor_that_was_set_is_read_back(anchored):
    cad, applied, _ = anchored

    got = cad.anchor_get(applied["post_ir"], "7F")
    assert got["status"] == "ok", got.get("reason")
    assert got["anchor"]["body"] == BODY

    listed = cad.anchor_list(applied["post_ir"])
    assert listed["malformed"] == []
    assert [a["handle"] for a in listed["anchors"]] == ["7F"]
    assert listed["anchors"][0]["body"] == BODY


def test_the_semantic_census_shows_the_values_of_a_native_drawing(anchored):
    _, applied, _ = anchored
    census = semantic_anchor.read_semantic_anchors(fake_router.load(applied["post_ir"]))

    assert list(census["anchors"]) == ["7F"]
    assert census["anchors"]["7F"]["ARIADNE_ANCHOR"]


def test_a_cleared_anchor_is_gone(anchored):
    cad, applied, tmp_path = anchored
    cleared = cad.anchor_clear(applied["staged_output"], "7F", str(tmp_path / "clear"),
                               author_agent="t")
    post_ir = cleared["patch_result"]["post_ir"]

    assert "tombstone" in cad.anchor_get(post_ir, "7F")["reason"]
    assert cad.anchor_list(post_ir)["count"] == 0


def test_the_xdata_probe_sees_what_it_wrote(anchored):
    _, _, tmp_path = anchored
    values = [{"code": 1000, "value": "wall"}, {"code": 1070, "value": 3}]
    report = op_roundtrip_probe.probe_entity_xdata_roundtrip(
        "ARIADNE_PROBE", values, str(tmp_path / "input.dwg"), str(tmp_path / "probe"))

    assert report["status"] == "ok", report.get("reason")
    assert report["actual_items"] == values


@pytest.mark.parametrize("key", ["rows", "items"])
def test_both_spellings_of_xdata_items_are_read(key):
    entity = {"handle": "7F", "xdata": [
        {"app": "TAGS", key: [{"code": 1000, "value": "wall"}]}]}

    census = semantic_anchor.read_semantic_anchors({"entities": [entity]})
    assert census["anchors"] == {"7F": {"TAGS": ["wall"]}}
    assert "xval:wall" in entity_identity.entity_identity_key(entity)
