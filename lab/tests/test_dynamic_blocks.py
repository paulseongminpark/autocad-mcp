from __future__ import annotations

from hashlib import sha256
from pathlib import Path

import pytest


@pytest.fixture(scope="module")
def sample(cad):
    folder = Path(cad.status()["autocad"]["console"]).parent / "Sample"
    drawing = next(folder.glob("*/Dynamic Blocks/Architectural - Metric.dwg"), None)
    if drawing is None:
        pytest.skip("this AutoCAD has no sample drawing with dynamic blocks")
    before = sha256(drawing.read_bytes()).hexdigest()
    yield drawing
    assert sha256(drawing.read_bytes()).hexdigest() == before


@pytest.fixture
def ask(cad, sample, tmp_path):
    def answer(operation, args, write_mode="read", drawing=sample):
        return cad.run_operation(operation, args, write_mode, str(drawing), str(tmp_path / operation))
    return answer


@pytest.fixture
def inserts(ask):
    listed = ask("inspect.dynblock.references", {"dynamic_only": 1})
    assert listed["status"] == "ok", listed.get("reason")
    return listed["result"]["references"]


def _property(inserts, fits):
    return next((insert["handle"], found) for insert in inserts for found in insert["properties"] if fits(found))


def test_the_dynamic_blocks_are_told_apart_from_the_others(ask):
    result = ask("inspect.dynblock.references", {"dynamic_only": 0})["result"]

    dynamic = [insert for insert in result["references"] if insert["is_dynamic_block"]]
    assert 0 < len(dynamic) == result["dynamic_block_reference_count"] <= result["block_reference_count"]
    assert len(dynamic[0]["properties"]) == dynamic[0]["property_count"] > 0
    assert {"name", "type", "value", "read_only", "show", "visible_in_current_visibility_state",
            "description", "units_type", "allowed_values"} <= set(dynamic[0]["properties"][0])


def test_one_insert_answers_like_the_list(ask, inserts):
    handle = inserts[0]["handle"]

    one = ask("inspect.dynblock.properties", {"handle": handle})["result"]

    assert one["is_dynamic_block"]
    assert (one["handle"], one["property_count"]) == (handle, inserts[0]["property_count"])


def test_a_new_value_is_in_the_saved_drawing(ask, inserts):
    handle, chosen = _property(inserts, lambda p: not p["read_only"] and len(p["allowed_values"]) >= 2)
    value = next(allowed for allowed in chosen["allowed_values"] if allowed != chosen["value"])

    wrote = ask("write.dynblock.property",
                {"handle": handle, "property_name": chosen["name"], "value": value}, "write_copy")

    assert wrote["status"] == "ok", wrote.get("reason")
    assert (wrote["result"]["value_before"], wrote["result"]["value_after"]) == (chosen["value"], value)
    assert wrote["result"]["changed"]
    saved = ask("inspect.dynblock.properties", {"handle": handle}, drawing=wrote["staged_result"])["result"]
    assert next(p["value"] for p in saved["properties"] if p["name"] == chosen["name"]) == value


@pytest.mark.parametrize("fits, value, error", [
    (lambda p: p["read_only"], 1, "PROPERTY_READ_ONLY"),
    (lambda p: not p["read_only"] and p["type"] == "real" and p["allowed_values"], 999999.0, "VALUE_NOT_ALLOWED"),
], ids=["read_only", "not_in_the_list"])
def test_a_value_that_cannot_be_set_is_refused(ask, inserts, fits, value, error):
    handle, chosen = _property(inserts, fits)

    refused = ask("write.dynblock.property",
                  {"handle": handle, "property_name": chosen["name"], "value": value}, "write_copy")

    assert (refused["status"], refused["error_code"]) == ("error", error)
