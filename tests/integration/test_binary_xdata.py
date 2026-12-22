from __future__ import annotations

import json
from hashlib import sha256
from pathlib import Path

DRAWING = Path(__file__).resolve().parents[1] / "fixtures" / "xdata_1004_binary_24bytes.dwg"


def _rows(value, code):
    if isinstance(value, dict):
        own = [value] if value.get("code") == code else []
        return own + [row for child in value.values() for row in _rows(child, code)]
    if isinstance(value, list):
        return [row for child in value for row in _rows(child, code)]
    return []


def test_the_drawing_is_the_one_the_digest_file_names():
    digest, name = DRAWING.with_suffix(".dwg.sha256").read_text(encoding="ascii").split()
    assert (digest.lower(), name) == (sha256(DRAWING.read_bytes()).hexdigest(), DRAWING.name)


def test_binary_xdata_is_read_as_hexadecimal(cad, tmp_path):
    read = cad.inspect(str(DRAWING), str(tmp_path), mode="rich", include_rich=True)

    assert read["status"] == "ok", read.get("reason")
    ir = json.loads(Path(read["dwg_graph_ir"]).read_text(encoding="utf-8-sig"))
    assert len(ir["entities"]) == 1
    (row,) = _rows(ir, 1004)
    assert (row["value_kind"], row["byte_count"], row["value"]) == ("binary", 24, bytes(range(24)).hex())
