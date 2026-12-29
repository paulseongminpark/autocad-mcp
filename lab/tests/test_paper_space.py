from __future__ import annotations

import build_from_ir
import cad_diff
import full_roundtrip_capstone as capstone
import ir_to_patch

LAYOUTS = [{"name": "Model", "tab_order": 0, "block_table_record_handle": "1F"},
           {"name": "A1", "tab_order": 1, "block_table_record_handle": "5D"},
           {"name": "A2", "tab_order": 2, "block_table_record_handle": "58"}]


def _ent(handle, geometry, owner="58"):
    return {"handle": handle, "dxf_name": geometry["kind"].upper(), "layer": "0", "owner_handle": owner,
            "space": "model" if owner == "1F" else "paper", "geometry": geometry}


def _line(handle, owner):
    return _ent(handle, {"kind": "line", "start": [0, 0, 0], "end": [1, 0, 0]}, owner)


def _ir(*entities):
    return {"entities": list(entities), "layouts": LAYOUTS, "symbol_tables": {"block_table_records": [
        {"handle": "1F", "name": "*Model_Space"}, {"handle": "58", "name": "*Paper_Space"},
        {"handle": "5D", "name": "*Paper_Space0"}]}}


def test_a_patch_draws_each_object_in_the_space_it_was_in():
    patch, deferred = ir_to_patch.build_patch_from_ir(_ir(_line("A", "1F"), _line("B", "58"), _line("C", "5D")), {}, "t")
    assert [(op["operation"], op["args"].get("block_name")) for op in patch["operations"]] == [
        ("create_line", None), ("append_block_entity", "*Paper_Space")]
    assert [(d["handle"], d["reason"]) for d in deferred] == [("C", "its layout is not rebuilt")]


def test_a_paper_object_that_cannot_be_drawn_is_told_with_a_reason():
    note = _ent("A", {"kind": "mtext", "position": [0, 0, 0], "text": "a"})
    patch, [told] = ir_to_patch.build_patch_from_ir(_ir(note), {}, "t")
    assert patch["operations"] == [] and told["handle"] == "A" and "unsupported" in told["reason"]


def test_a_paper_hatch_stays_tied_to_its_boundary():
    points = [{"point": [0, 0]}, {"point": [9, 0]}, {"point": [9, 9]}]
    edge = _ent("A", {"kind": "lwpolyline", "vertices": points, "closed": True})
    hatch = _ent("B", {"kind": "hatch", "normal": [0, 0, 1], "pattern_name": "SOLID", "is_solid_fill": True, "is_associative": True,
                       "loops": [{"loop_type": 3, "vertices": points}], "assoc_source_handles": [["A"]]})
    operations = ir_to_patch.build_patch_from_ir(_ir(edge, hatch), {}, "t")[0]["operations"]
    assert [op["operation"] for op in operations] == ["append_block_entity", "append_block_entity", "relink_hatch_assoc"]
    assert operations[-1]["args"]["block_name"] == "*Paper_Space"


def test_a_dxf_has_the_layouts_of_the_drawing():
    doc, report = build_from_ir.build_dxf_from_ir(_ir(_line("A", "1F"), _line("B", "58"), _line("C", "5D"), _line("D", "5D")))
    assert {layout.name: len(layout) for layout in doc.layouts} == {"Model": 1, "A2": 1, "A1": 2}
    assert doc.paperspace().name == "A2" and report.to_dict()["errors"] == {}


def test_the_verdict_compares_paper_objects_too():
    pre, post = _ir(_line("A", "58")), _ir()
    diff = cad_diff.compute_diff(pre, post, comparison_basis="geometry", diff_scope=capstone.DIFF_SCOPE)
    assert capstone.per_kind_verdict(pre, diff)["totals"]["diff0_count"] == 0
