import json
from pathlib import Path


ROOT = Path(__file__).resolve().parents[1]


def test_capabilities_keep_legacy_dwg_truth_aliases():
    caps = json.loads((ROOT / "config" / "autocad_router_capabilities.json").read_text(encoding="utf-8"))

    assert caps["intent_aliases"]["batch_extract"] == "dwg_truth_autocad"
    assert caps["intent_aliases"]["db_read"] == "dwg_truth_autocad"
    assert caps["intent_aliases"]["native_sdk_validate"] == "dwg_truth_autocad"
