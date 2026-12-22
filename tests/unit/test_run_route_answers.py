from __future__ import annotations

import json
import os
import shutil
import subprocess
import sys
from pathlib import Path

import pytest

ROOT = Path(__file__).resolve().parents[2]
RUN_ROUTE = ROOT / "tools" / "run_route.py"
READING_ROUTES = [
    "dxf_fast_secondary", "ifc_bim_semantic", "solid_brep_occ", "mesh_analysis",
    "pointcloud_route", "geo_vector_route", "pdf_svg_vector_route",
    "raster_compare_route",
]
TINY_CLOUD = """ply
format ascii 1.0
element vertex 2
property float x
property float y
property float z
end_header
0 0 0
1 2 3
"""
TINY_PCD = """VERSION .7
FIELDS x y z
SIZE 4 4 4
TYPE F F F
COUNT 1 1 1
WIDTH 2
HEIGHT 1
VIEWPOINT 0 0 0 1 0 0 0
POINTS 2
DATA ascii
0 0 0
1 2 3
"""


def _run(route, *args):
    return subprocess.run(
        [sys.executable, str(RUN_ROUTE), "--route", route, *args],
        stdin=subprocess.DEVNULL, capture_output=True, text=True, encoding="utf-8",
        errors="replace", env=dict(os.environ, PYTHONIOENCODING="utf-8"),
        timeout=120, check=False)


def _answer(completed):
    answer = json.loads(completed.stdout)
    if answer["status"] == "unavailable":
        pytest.skip("%s is not installed" % answer["missing_tool"])
    return answer


@pytest.mark.parametrize("content", [b"", b"this is not a drawing\n"],
                         ids=["empty", "garbage"])
@pytest.mark.parametrize("route, suffix", [
    ("dxf_fast_secondary", ".dxf"), ("ifc_bim_semantic", ".ifc"),
    ("solid_brep_occ", ".step"), ("solid_brep_occ", ".brep"),
    ("mesh_analysis", ".obj"), ("pointcloud_route", ".ply"),
    ("pointcloud_route", ".las"), ("geo_vector_route", ".geojson"),
    ("pdf_svg_vector_route", ".svg"), ("pdf_svg_vector_route", ".pdf"),
    ("raster_compare_route", ".png"),
])
def test_an_unreadable_input_is_answered_as_an_error(tmp_path, route, suffix, content):
    drawing = tmp_path / ("input" + suffix)
    drawing.write_bytes(content)

    completed = _run(route, "--input", str(drawing))
    answer = _answer(completed)

    assert answer["route"] == route
    assert answer["status"] == "error"
    assert answer["error"]
    assert answer["detail"]
    assert completed.returncode == 5
    assert completed.stderr == ""


@pytest.mark.parametrize("name, content", [
    ("cloud.ply", TINY_CLOUD), ("점군.ply", TINY_CLOUD), ("점군.pcd", TINY_PCD)])
def test_a_readable_cloud_is_still_answered(tmp_path, name, content):
    cloud = tmp_path / name
    cloud.write_text(content)

    completed = _run("pointcloud_route", "--input", str(cloud))
    answer = _answer(completed)

    assert (answer["status"], answer["point_count"]) == ("ok", 2)
    assert completed.returncode == 0


def test_pictures_with_korean_names_are_compared(tmp_path):
    before, after = tmp_path / "앞.png", tmp_path / "뒤.png"
    for picture in (before, after):
        shutil.copyfile(ROOT / "tests" / "fixtures" / "tiny_white.png", picture)

    completed = _run("raster_compare_route", "--input", str(before), "--input2", str(after))
    answer = _answer(completed)

    assert (answer["status"], answer["mean_intensity"]) == ("ok", 255.0) or answer["compare_note"], answer


@pytest.mark.parametrize("route", READING_ROUTES)
@pytest.mark.parametrize("args, error", [
    ([], "input_required"), (["--input", "no_such_input.x"], "input_not_found"),
])
def test_a_missing_input_ends_the_same_way_on_every_route(route, args, error):
    completed = _run(route, *args)

    answer = json.loads(completed.stdout)
    assert (answer["route"], answer["status"], answer["error"]) == (route, "error", error)
    assert completed.returncode == 4
