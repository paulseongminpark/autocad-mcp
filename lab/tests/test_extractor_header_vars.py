from __future__ import annotations

import json

import jsonschema


from places import ROOT

from ir_builder import build_ir_from_database_graph  # noqa: E402


SCHEMA = ROOT / "schemas" / "dwg_graph_ir.v1.schema.json"

HEADER_VARS = {
    "XCLIPFRAME": 2,
    "DGNFRAME": 1,
    "PDFFRAME": 0,
    "LTSCALE": 800.0,
    "PSLTSCALE": True,
    "MSLTSCALE": False,
    "CELTSCALE": 1.5,
    "FILLMODE": True,
    "PLINEGEN": False,
    "INSUNITS": 4,
    "MIRRTEXT": False,
    "ATTMODE": 1,
    "PDMODE": 3,
    "PDSIZE": 2.5,
}

# #48: no AcDbDatabase getter -- read from the NOD "AcDbVariableDictionary",
# emitted only when the dictionary entry is actually readable.
DICTIONARY_VARS = {
    "WIPEOUTFRAME": 1,
    "IMAGEFRAME": 1,
    "FRAME": 3,
}


def test_ir_builder_preserves_dictionary_var_trio_and_schema_accepts_them():
    merged = {**HEADER_VARS, **DICTIONARY_VARS}
    graph = {
        "modelspace_entities": 0,
        "entities": [],
        "database": {"header_vars": merged},
    }

    ir = build_ir_from_database_graph(graph, {"dwg_path": "fixture.dwg"})

    assert ir["database"]["header_vars"] == merged
    schema = json.loads(SCHEMA.read_text(encoding="utf-8-sig"))
    jsonschema.Draft7Validator(schema).validate(ir)


def test_ir_builder_preserves_header_var_types_and_schema_accepts_them():
    graph = {
        "modelspace_entities": 0,
        "entities": [],
        "database": {"header_vars": HEADER_VARS},
    }

    ir = build_ir_from_database_graph(graph, {"dwg_path": "fixture.dwg"})

    assert ir["database"]["header_vars"] == HEADER_VARS
    schema = json.loads(SCHEMA.read_text(encoding="utf-8-sig"))
    jsonschema.Draft7Validator(schema).validate(ir)
