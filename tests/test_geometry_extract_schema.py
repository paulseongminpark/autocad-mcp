import json
from pathlib import Path

import pytest
from jsonschema import Draft202012Validator

ROOT = Path(__file__).resolve().parents[1]
SCHEMA = Draft202012Validator(json.loads((ROOT / "schemas" / "dwg_geometry_extract.schema.json").read_text(encoding="utf-8")))


@pytest.fixture
def extract():
    return json.loads((ROOT / "tests" / "AutocadMcp.Tests" / "data" / "extract" / "kinds.json").read_text(encoding="utf-8"))


def test_the_list_of_a_drawing_with_every_kind_of_entity_passes(extract):
    assert len({e["type"] for e in extract["entities"]}) > 30
    assert [e.message for e in SCHEMA.iter_errors(extract)] == []


@pytest.mark.parametrize("name", ["handle", "runtime_type", "visible", "geometry"])
def test_an_entity_without_one_of_its_fields_does_not(extract, name):
    del extract["entities"][0][name]
    assert not SCHEMA.is_valid(extract)
