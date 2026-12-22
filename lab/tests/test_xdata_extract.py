def test_xdata_contract_shape_for_synthetic_rows() -> None:
    entity = {
        "handle": "ABCD",
        "xdata": [
            {
                "app": "AUTOCAD_MCP_APP",
                "rows": [
                    {"code": 1000, "value": "text"},
                    {"code": 1005, "value": "FF"},
                    {"code": 1040, "value": 1.25},
                    {"code": 1070, "value": 7},
                    {"code": 1010, "value": [1.0, 2.0, 3.0]},
                ],
            }
        ],
    }

    groups = entity["xdata"]
    assert groups
    for group in groups:
        assert set(group) == {"app", "rows"}
        assert isinstance(group["app"], str)
        assert group["rows"]
        for row in group["rows"]:
            assert set(row) == {"code", "value"}
            assert isinstance(row["code"], int)

    rows = groups[0]["rows"]
    assert isinstance(rows[1]["value"], str)
    assert isinstance(rows[2]["value"], float)
    assert isinstance(rows[3]["value"], int)
    assert rows[4]["value"] == [1.0, 2.0, 3.0]
