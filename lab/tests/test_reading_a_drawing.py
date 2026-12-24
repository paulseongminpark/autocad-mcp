from __future__ import annotations

import json
import os
from collections import Counter
from hashlib import sha256
from pathlib import Path

from places import LAB, ROOT

DRAWING = ROOT / "tests" / "fixtures" / "native_sample.dwg"


def test_a_drawing_is_read_in_place(cad, tmp_path):
    before = sha256(DRAWING.read_bytes()).hexdigest()

    read = cad.inspect(str(DRAWING), str(tmp_path), mode="graph")

    assert (read["schema"], read["status"]) == ("autocad_mcp.cadctl.inspect.v1", "ok"), read.get("reason")
    assert (tmp_path / "cad_job.json").is_file() and (tmp_path / "cad_result.json").is_file()
    assert not list(tmp_path.rglob("*.dwg"))
    assert sha256(DRAWING.read_bytes()).hexdigest() == before


def test_every_entity_of_the_drawing_is_counted(sample_read, sample_ir):
    known = json.loads((LAB / "tests" / "golden" / "expected_counts.json").read_text(encoding="utf-8-sig"))
    counts = sample_ir["diagnostics"]

    assert (sample_ir["schema"], sample_ir["coverage_level"]) == ("autocad_mcp.dwg_graph_ir.v1", "native_full")
    assert os.path.samefile(sample_ir["source"]["dwg_path"], DRAWING)
    assert sample_read["entity_count"] == counts["entity_count"] == len(sample_ir["entities"]) == known["modelspace_total"]
    assert Counter(entity["dxf_name"] for entity in sample_ir["entities"]) == counts["entities_by_type"] == known["by_type"]
    sections = {**sample_ir, **sample_ir["symbol_tables"]}
    assert {name: len(sections[name]) for name in known["native_full_rich_counts"]} == known["native_full_rich_counts"]


def test_korean_layer_names_come_through(sample_ir):
    names = [layer["name"] for layer in sample_ir["symbol_tables"]["layers"]]

    assert "X-평면도(기본형)$0$TEXT" in names
    assert not [name for name in names if "\N{REPLACEMENT CHARACTER}" in name]
