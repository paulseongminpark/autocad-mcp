import places
import pytest

import cadctl

SAMPLE = places.ROOT / "tests" / "fixtures" / "native_sample.dwg"


@pytest.fixture(scope="session")
def cad():
    program = cadctl.Cad()
    if not program.status()["autocad"]["found"]:
        pytest.skip("AutoCAD is not installed")
    return program


@pytest.fixture(scope="session")
def sample_read(cad, tmp_path_factory):
    folder = tmp_path_factory.mktemp("sample")
    read = cad.inspect(str(SAMPLE), str(folder), mode="graph")
    assert read["status"] == "ok", read.get("reason")
    return read


@pytest.fixture(scope="session")
def sample_ir(sample_read):
    import ir_builder
    return ir_builder.load_ir(sample_read["dwg_graph_ir"])
