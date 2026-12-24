import sys
from pathlib import Path

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "tools"))

import cadctl


@pytest.fixture(scope="session")
def cad():
    program = cadctl.Cad()
    if not program.status()["autocad"]["found"]:
        pytest.skip("AutoCAD is not installed")
    return program
