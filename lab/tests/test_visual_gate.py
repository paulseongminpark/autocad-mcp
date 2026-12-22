#!/usr/bin/env python3
from __future__ import annotations

import json
import tempfile
from pathlib import Path

import pytest


import ir_builder
import visual_gate as vg
from places import ROOT


def _write_json(path: Path, obj) -> Path:
    path.write_text(json.dumps(obj, ensure_ascii=False, indent=2), encoding="utf-8")
    return path


def _post_with_added_line(pre, handle="2FF"):
    post = json.loads(json.dumps(pre))
    post["entities"].append(
        {
            "handle": handle,
            "class": "AcDbLine",
            "dxf_name": "LINE",
            "owner_handle": "1F",
            "space": "model",
            "layer": "AUTOCAD_MCP_PROBE",
            "bbox": [0.0, 0.0, 0.0, 5.0, 5.0, 0.0],
            "geometry": {"kind": "line", "start": [0.0, 0.0, 0.0], "end": [5.0, 5.0, 0.0]},
            "source": {"extractor": "test", "decoded": True},
        }
    )
    post["diagnostics"]["entity_count"] = len(post["entities"])
    return post


def _diff_added(handle="2FF"):
    return {
        "schema": "autocad_mcp.cad_diff.v1",
        "diff_id": f"test-added-{handle}",
        "changed_handles": [
            {"handle": handle, "change": "added", "dxf_name": "LINE", "layer": "AUTOCAD_MCP_PROBE"}
        ],
        "summary": {"created_count": 1, "modified_count": 0, "deleted_count": 0},
    }


def test_same_file_baseline_sets_threshold_from_measurement():
    pre = ir_builder.make_fixture_ir()
    with tempfile.TemporaryDirectory() as td:
        td_path = Path(td)
        pre_path = _write_json(td_path / "pre.json", pre)
        baseline = vg.measure_same_file_baseline(str(pre_path), out_dir=str(td_path / "baseline"))
        gate = vg.visual_gate_from_ir_paths(
            str(pre_path),
            str(pre_path),
            diff_path=None,
            out_dir=str(td_path / "gate"),
        )

    assert baseline["status"] == "ok"
    assert baseline["baseline_ssim"] == pytest.approx(1.0, abs=1e-6)
    assert baseline["threshold"] == pytest.approx(1.0, abs=1e-6)
    assert gate["status"] == "ok"
    assert gate["pass"] is True
    assert gate["ssim"] == pytest.approx(1.0, abs=1e-6)
    assert gate["threshold"] == pytest.approx(1.0, abs=1e-6)


def test_visual_gate_fails_when_render_changes_below_threshold():
    pre = ir_builder.make_fixture_ir()
    post = _post_with_added_line(pre)
    diff = _diff_added()
    with tempfile.TemporaryDirectory() as td:
        td_path = Path(td)
        pre_path = _write_json(td_path / "pre.json", pre)
        post_path = _write_json(td_path / "post.json", post)
        diff_path = _write_json(td_path / "diff.json", diff)
        gate = vg.visual_gate_from_ir_paths(
            str(pre_path),
            str(post_path),
            diff_path=str(diff_path),
            out_dir=str(td_path / "gate"),
        )

    assert gate["status"] == "mismatch"
    assert gate["pass"] is False
    assert gate["ssim"] < gate["threshold"]


def test_svg_raster_artifacts_are_written():
    pre = ir_builder.make_fixture_ir()
    with tempfile.TemporaryDirectory() as td:
        td_path = Path(td)
        pre_path = _write_json(td_path / "pre.json", pre)
        gate = vg.visual_gate_from_ir_paths(
            str(pre_path),
            str(pre_path),
            diff_path=None,
            out_dir=str(td_path / "gate"),
        )
        assert Path(gate["before_png"]).is_file()
        assert Path(gate["after_png"]).is_file()
        assert Path(gate["visual_artifact"]).is_file()


def test_a_line_added_to_a_real_drawing_is_the_one_change_the_gate_sees(cad, tmp_path):
    patch = {
        "schema": "autocad_mcp.cad_patch.v1",
        "patch_id": "visual-gate",
        "target_dwg": {"staged_path": "staged.dwg"},
        "operations": [{"operation": "create_line", "args": {"start": [0, 0, 0], "end": [50, 50, 0]}}],
        "postconditions": [{"subject": "entity_count", "op": "delta_eq", "value": 1}],
        "policy": {"staged_copy": True},
    }
    out = tmp_path / "patched"
    applied = cad.patch_apply_staged(patch, ROOT / "tests" / "fixtures" / "geometry_shapes.dwg", out)
    assert applied["status"] == "ok", applied

    gate = vg.visual_gate_from_ir_paths(
        str(out / "pre" / "dwg_graph_ir.json"),
        str(out / "post" / "dwg_graph_ir.json"),
        diff_path=str(out / "cad_diff.json"),
        out_dir=str(tmp_path / "gate"),
    )

    assert gate["baseline"]["baseline_ssim"] == pytest.approx(1.0, abs=1e-6)
    assert gate["status"] == "mismatch", gate
    assert gate["ssim"] < 1.0
    assert gate["visual_diff_counts"] == {"created": 1, "modified": 0, "deleted": 0}
