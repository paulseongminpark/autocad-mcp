from __future__ import annotations

from hashlib import sha256
from pathlib import Path

import patch_engine

DRAWING = Path(__file__).resolve().parents[1] / "fixtures" / "native_sample.dwg"
ONE_LINE = {
    "schema": "autocad_mcp.cad_patch.v1",
    "patch_id": "one-line",
    "target_dwg": {"staged_path": "staged.dwg", "original_path": str(DRAWING)},
    "operations": [
        {"step_id": "s1", "operation": "create_line",
         "args": {"start": {"x": 0, "y": 0, "z": 0}, "end": {"x": 1000, "y": 0, "z": 0}, "layer": "0"}},
    ],
    "postconditions": [{"subject": "entity_count", "op": "delta_eq", "value": 1}],
    "policy": {"staged_copy": True, "write_mode": "write_copy"},
}


def test_a_line_goes_into_a_new_drawing_and_the_original_stays(cad, tmp_path):
    before = sha256(DRAWING.read_bytes()).hexdigest()

    result = patch_engine.apply_staged(ONE_LINE, str(DRAWING), str(tmp_path))

    assert result["status"] == "ok", result.get("reason")
    assert result["original_unchanged"]["unchanged"] is True
    assert result["diff_summary"]["created_count"] == 1
    assert Path(result["journal"]).is_file()
    assert Path(result["staged_output"]).parent == tmp_path
    assert sha256(DRAWING.read_bytes()).hexdigest() == before
