import json
from pathlib import Path


ROOT = Path(__file__).resolve().parents[1]
SCHEMA = ROOT / "schemas" / "dwg_geometry_extract.schema.json"


def test_geometry_schema_requires_coordinate_entities():
    schema = json.loads(SCHEMA.read_text(encoding="utf-8"))

    assert schema["title"] == "DWG Native Geometry Extract"
    entity_schema = schema["properties"]["entities"]["items"]
    required = set(entity_schema["required"])
    assert {"handle", "object_id", "type", "layer", "geometry"}.issubset(required)
    geometry_kind = entity_schema["properties"]["geometry"]["properties"]["kind"]
    assert "line" in geometry_kind["enum"]
    assert "polyline" in geometry_kind["enum"]
    assert "arc" in geometry_kind["enum"]
    assert "circle" in geometry_kind["enum"]
    assert "block_reference" in geometry_kind["enum"]
