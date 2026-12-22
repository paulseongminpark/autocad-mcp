from __future__ import annotations

import json

import jsonschema


from places import ROOT

from ir_builder import build_ir_from_database_graph  # noqa: E402


SCHEMA = ROOT / "schemas" / "dwg_graph_ir.v1.schema.json"


def test_ir_builder_preserves_sortents_pairs_and_schema_accepts_them():
    sortents = [["10", "A"], ["11", "9"]]
    graph = {
        "modelspace_entities": 0,
        "entities": [],
        "block_table_records": [
            {
                "handle": "1F",
                "name": "*Model_Space",
                "is_layout": True,
                "entity_count": 0,
                "sortents": sortents,
            }
        ],
    }

    ir = build_ir_from_database_graph(graph, {"dwg_path": "fixture.dwg"})

    assert ir["symbol_tables"]["block_table_records"][0]["sortents"] == sortents
    schema = json.loads(SCHEMA.read_text(encoding="utf-8-sig"))
    jsonschema.Draft7Validator(schema).validate(ir)
