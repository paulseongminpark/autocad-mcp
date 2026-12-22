from __future__ import annotations

import sys
from pathlib import Path

import pytest

_TOOLS = Path(__file__).resolve().parents[2] / "tools"
if str(_TOOLS) not in sys.path:
    sys.path.insert(0, str(_TOOLS))

import cad_diff  # noqa: E402
import cadctl  # noqa: E402
import run_job  # noqa: E402

from tests.unit import fake_router  # noqa: E402

WALL = {"app": "TAGS", "rows": [{"code": 1000, "value": "wall"}]}
DOOR = {"app": "TAGS", "rows": [{"code": 1000, "value": "door"}]}
OTHER = {"app": "OTHER", "rows": [{"code": 1070, "value": 1}]}


def _ir(*xdata):
    entities = []
    for i, blocks in enumerate(xdata):
        entity = {"handle": "A%d" % i, "dxf_name": "LINE", "layer": "0", "space": "model",
                  "bbox": [0.0, 0.0, 0.0, 1.0, 0.0, 0.0],
                  "geometry": {"kind": "line", "start": [0.0, 0.0, 0.0],
                               "end": [1.0, 0.0, 0.0]}}
        if blocks is not None:
            entity["xdata"] = blocks
        entities.append(entity)
    return {"schema": "ariadne.dwg_graph_ir.v1", "entities": entities}


@pytest.mark.parametrize("before, after", [
    (None, [WALL]), ([WALL], None), ([WALL], [DOOR]), ([WALL], [WALL, OTHER]),
])
def test_an_xdata_change_counts_as_a_modification(before, after):
    diff = cad_diff.compute_diff(_ir(before, None), _ir(after, None))

    assert diff["summary"]["modified"] == 1
    assert diff["summary"]["unchanged"] == 1
    record, = diff["changed_handles"]
    assert record["handle"] == "A0"
    assert record["fields"] == [{"field": "xdata", "before": before, "after": after}]
    assert diff["diff_id"] != cad_diff.compute_diff(
        _ir(before, None), _ir(before, None))["diff_id"]


@pytest.mark.parametrize("before, after", [
    (None, []),
    ([WALL, OTHER], [OTHER, WALL]),
    ([WALL], [{"app": "TAGS", "items": WALL["rows"]}]),
])
def test_the_same_xdata_written_differently_is_unchanged(before, after):
    assert cad_diff.compute_diff(_ir(before), _ir(after))["summary"]["modified"] == 0


def test_a_geometry_basis_diff_still_answers_about_geometry_only():
    diff = cad_diff.compute_diff(_ir([WALL]), _ir([DOOR]), comparison_basis="geometry")

    assert diff["summary"]["unchanged"] == 1
    assert diff["changed_handles"] == []


def test_setting_an_anchor_passes_validation(tmp_path, monkeypatch):
    fake_router.FakeRouter(tmp_path / "home").install(monkeypatch, run_job)
    dwg = fake_router.save(tmp_path / "input.dwg",
                           fake_router.drawing([fake_router.line("7F")]))

    answer = cadctl.Cad().anchor_set(str(dwg), "7F", {"meaning": "wall"},
                                     str(tmp_path / "out"), author_agent="t")

    assert answer["status"] == "ok", answer["patch_result"].get("reason")
    assert answer["patch_result"]["diff_summary"]["modified_count"] == 1
    assert answer["patch_result"]["validation_status"] == "pass"
