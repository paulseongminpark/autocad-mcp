from validate_dwg_geometry_extract import validate


LINE = {"handle": "2A", "type": "LINE", "geometry": {"kind": "line", "start": {"x": 0}, "end": {"x": 1}}}


def test_the_count_of_the_summary_must_be_the_count_of_the_entities():
    assert validate({"entities": [LINE], "summary": {"modelspace_count": 1}})["status"] == "PASS"
    assert validate({"entities": [LINE], "summary": {"modelspace_count": 2}})["status"] == "FAIL"


def test_a_line_without_coordinates_is_an_error():
    bare = {**LINE, "geometry": {"kind": "line"}}
    assert validate({"entities": [bare], "summary": {"modelspace_count": 1}})["errors"] == ["LINE:2A missing start/end"]
