from __future__ import annotations

import hashlib
import json
import math
import sys
from pathlib import Path


REPO = Path(__file__).resolve().parents[2]
E2 = REPO / "tools" / "e2"
if str(E2) not in sys.path:
    sys.path.insert(0, str(E2))

import build_l0_detector_population as builder  # noqa: E402
from instruments import dwg_graph_to_worldir, worldir_oracle  # noqa: E402


def _native_graph(drawing_id: str) -> dict:
    return {
        "schema": "autocad_mcp.dwg_graph_ir.v1",
        "coverage_level": "native_full",
        "source": {"sha256": drawing_id, "dwg_name": "source.dwg"},
        "symbol_tables": {
            "block_table_records": [
                {"handle": "1F", "name": "*Model_Space", "is_layout": True, "origin": [0, 0, 0]},
                {"handle": "A", "name": "A", "is_layout": False, "origin": [0, 0, 0]},
            ]
        },
        "entities": [
            {
                "handle": "I1",
                "dxf_name": "INSERT",
                "owner_handle": "1F",
                "space": "model",
                "layer": "0",
                "block_record_handle": "A",
                "geometry": {
                    "kind": "block_reference",
                    "position": [0, 0, 0],
                    "scale": [1, 1, 1],
                    "rotation": 0,
                },
                "xclip": {
                    "enabled": True,
                    "inverted": False,
                    "boundary_block": [[0, -1], [5, -1], [5, 2], [0, 2]],
                },
            }
        ],
        "block_definitions": [
            {
                "handle": "A",
                "name": "A",
                "origin": [0, 0, 0],
                "entity_count": 5,
                "def_entities": [
                    {
                        "handle": "WALL_VISIBLE",
                        "dxf_name": "LINE",
                        "owner_handle": "A",
                        "space": "block",
                        "layer": builder.WALL_LAYERS[0],
                        "geometry": {"kind": "line", "start": [1, 0, 0], "end": [4, 0, 0]},
                    },
                    {
                        "handle": "WALL_CLIPPED",
                        "dxf_name": "LINE",
                        "owner_handle": "A",
                        "space": "block",
                        "layer": builder.WALL_LAYERS[0],
                        "geometry": {"kind": "line", "start": [6, 0, 0], "end": [8, 0, 0]},
                    },
                    {
                        "handle": "OTHER_VISIBLE",
                        "dxf_name": "LINE",
                        "owner_handle": "A",
                        "space": "block",
                        "layer": "N1",
                        "geometry": {"kind": "line", "start": [1, 1, 0], "end": [4, 1, 0]},
                    },
                    {
                        "handle": "OTHER_VISIBLE_2",
                        "dxf_name": "LINE",
                        "owner_handle": "A",
                        "space": "block",
                        "layer": "N1",
                        "geometry": {"kind": "line", "start": [1, 1.5, 0], "end": [4, 1.5, 0]},
                    },
                    {
                        "handle": "ARC_VISIBLE",
                        "dxf_name": "ARC",
                        "owner_handle": "A",
                        "space": "block",
                        "layer": "N1",
                        "geometry": {
                            "kind": "arc",
                            "center": [2, 1, 0],
                            "radius": 0.5,
                            "start_angle": 0.0,
                            "end_angle": math.pi / 2,
                        },
                    },
                ],
            }
        ],
    }


def _write_oracle(
    path: Path,
    drawing_id: str,
    by_layer: dict[str, set[str]],
    *,
    geometry_scope: str | None,
    legacy: bool = False,
) -> None:
    def digest(candidate: Path) -> str:
        return hashlib.sha256(candidate.read_bytes()).hexdigest()

    if legacy:
        evidence = []
        for name, payload in (("native.json", b"native"), ("binding.json", b"binding")):
            evidence_path = path.parent / f"{path.stem}_{name}"
            evidence_path.write_bytes(payload)
            evidence.append(
                {
                    "path": str(evidence_path),
                    "sha256": hashlib.sha256(payload).hexdigest(),
                }
            )
        oracle = {
            "schema": "ariadne.e2.target_population_oracle.v1",
            "oracle": "autocad.native_display_membership.v1",
            "status": "PASS",
            "drawing_id": drawing_id,
            "evidence": evidence,
            "targets": [
                {
                    "target_id": f"target-{index:03d}",
                    "layer": layer,
                    "native_visible_source_segments": len(ids),
                    "native_visible_segment_ids": sorted(ids),
                }
                for index, (layer, ids) in enumerate(sorted(by_layer.items()), start=1)
            ],
        }
        if geometry_scope is not None:
            oracle["geometry_scope"] = geometry_scope
        path.write_text(json.dumps(oracle), encoding="utf-8")
        return

    source_path = next(
        candidate
        for candidate in sorted(
            path.parent.glob("*.dwg"),
            key=lambda candidate: (candidate.name != "source.dwg", candidate.name),
        )
        if digest(candidate) == drawing_id
    )
    scope = geometry_scope or "strict_layer_entities_v1"
    staged_path = path.parent / f"{path.stem}_staged.dwg"
    staged_path.write_bytes(source_path.read_bytes())
    raw_path = path.parent / f"{path.stem}_native.json"
    raw_path.write_text('{"native":true}', encoding="utf-8")
    attended_path = path.parent / f"{path.stem}_attended.json"
    attended_path.write_text('{"receipt":true}', encoding="utf-8")
    manifest_path = path.parent / f"{path.stem}_manifest.json"
    manifest_path.write_text('{"manifest":true}', encoding="utf-8")
    binding_path = path.parent / f"{path.stem}_binding.json"
    binding = {
        "schema": "ariadne.e2.native_display_binding.v1",
        "source_path": str(source_path.resolve()),
        "source_sha256": drawing_id,
        "staged_path": str(staged_path.resolve()),
        "staged_sha256_before": digest(staged_path),
        "geometry_scope": scope,
        "native_job_out_path": str(raw_path.resolve()),
        "native_job_out_sha256": digest(raw_path),
        "attended_final_receipt": {
            "path": str(attended_path.resolve()),
            "sha256": digest(attended_path),
        },
        "native_build_manifest": {
            "path": str(manifest_path.resolve()),
            "sha256": digest(manifest_path),
        },
    }
    binding_path.write_text(json.dumps(binding), encoding="utf-8")
    evidence = [
        {"path": str(candidate.resolve()), "sha256": digest(candidate)}
        for candidate in (raw_path, attended_path, binding_path, manifest_path)
    ]
    receipt_path = path.parent / f"{path.stem}_receipt.json"
    oracle = {
        "schema": "ariadne.e2.target_population_oracle.v1",
        "oracle": "autocad.native_display_membership.v1",
        "status": "OBSERVED",
        "claim_scope": "instrument_observation_only",
        "producer_receipt_required": True,
        "producer_receipt_path": str(receipt_path.resolve()),
        "downstream_experiment_guard_required": True,
        "geometry_scope": scope,
        "drawing_id": drawing_id,
        "evidence": evidence,
        "targets": [
            {
                "target_id": f"target-{index:03d}",
                "layer": layer,
                "native_source_entity_templates": len(ids),
                "expected_source_segments": len(ids),
                "native_visible_source_segments": len(ids),
                "clipped_away_source_segments": 0,
                "excluded_curved_source_segments": 0,
                "excluded_degenerate_source_segments": 0,
                "excluded_unsupported_entity_templates": 0,
                "native_visible_segment_ids": sorted(ids),
            }
            for index, (layer, ids) in enumerate(sorted(by_layer.items()), start=1)
        ],
    }
    path.write_text(json.dumps(oracle), encoding="utf-8")
    oracle_hash = digest(path)
    receipt = {
        "schema": "autocad_mcp.cadctl.display_membership.v1",
        "status": "PASS",
        "operation": "e2.inspect.xclip_membership",
        "geometry_scope": scope,
        "claim_scope": "instrument_observation_only",
        "downstream_experiment_guard_required": True,
        "authoritative_completion_marker": str(receipt_path.resolve()),
        "target_population_oracle": str(path.resolve()),
        "target_population_oracle_sha256": oracle_hash,
        "final_evidence_sha256": {
            "source": digest(source_path),
            "staged_dwg": digest(staged_path),
            "native_job_out": digest(raw_path),
            "attended_final_receipt": digest(attended_path),
            "binding": digest(binding_path),
            "observation_oracle": oracle_hash,
            "native_build_manifest": digest(manifest_path),
        },
    }
    receipt_path.write_text(json.dumps(receipt), encoding="utf-8")


def _world_and_ids(graph: dict) -> tuple[dict, dict[str, set[str]]]:
    world = worldir_oracle.expand_world_ir(dwg_graph_to_worldir.adapt(graph))
    by_layer: dict[str, set[str]] = {}
    for segment in world["segments"]:
        if segment["kind"] not in builder.LINEAR_KINDS:
            continue
        by_layer.setdefault(segment["source_layer"], set()).add(segment["placed_uid"])
    return world, by_layer


def _build_layer_mapping(tmp_path: Path, source_bytes: bytes) -> dict[str, str]:
    tmp_path.mkdir()
    source = tmp_path / "source.dwg"
    source.write_bytes(source_bytes)
    drawing_id = hashlib.sha256(source_bytes).hexdigest()
    graph_value = _native_graph(drawing_id)
    graph = tmp_path / "full_native_graph.json"
    graph.write_text(json.dumps(graph_value), encoding="utf-8")
    _, by_layer = _world_and_ids(graph_value)
    full_oracle = tmp_path / "full_oracle.json"
    _write_oracle(full_oracle, drawing_id, by_layer, geometry_scope="linear_segments_v1")
    positive_oracle = tmp_path / "positive_oracle.json"
    _write_oracle(
        positive_oracle,
        drawing_id,
        {layer: by_layer.get(layer, set()) for layer in builder.WALL_LAYERS},
        geometry_scope=None,
    )
    contract = tmp_path / "SPEC.md"
    contract.write_text("owner positive layer anchors only", encoding="utf-8")
    result = builder.build_population(
        native_graph=graph,
        source_dwg=source,
        full_linear_oracle=full_oracle,
        positive_oracle=positive_oracle,
        label_contract=contract,
        out_dir=tmp_path / "out",
    )
    assert result["status"] == "PASS_WITH_DEFERRAL"
    truth = json.loads((tmp_path / "out" / "detector_truth.json").read_text(encoding="utf-8"))
    model = json.loads((tmp_path / "out" / "detector_input.seg.json").read_text(encoding="utf-8"))
    source_layer_by_id = {
        record["placed_uid"]: record["source_layer"] for record in truth["records"]
    }
    return {
        source_layer_by_id[row["handle"]]: row["layer"] for row in model["segments"]
    }


def test_layer_pseudonyms_are_salted_per_drawing_without_changing_the_partition(
    tmp_path: Path,
):
    first = _build_layer_mapping(tmp_path / "first", b"immutable-dwg-0")
    second = _build_layer_mapping(tmp_path / "second", b"immutable-dwg-2")

    assert set(first) == set(second) == {builder.WALL_LAYERS[0], "N1"}
    assert set(first.values()) == set(second.values()) == {"L000001", "L000002"}
    assert first != second


def test_build_population_separates_truth_and_cue_free_model_input(tmp_path: Path):
    source = tmp_path / "source.dwg"
    source.write_bytes(b"immutable-dwg")
    drawing_id = hashlib.sha256(source.read_bytes()).hexdigest()
    graph_value = _native_graph(drawing_id)
    graph = tmp_path / "full_native_graph.json"
    graph.write_text(json.dumps(graph_value), encoding="utf-8")
    world, by_layer = _world_and_ids(graph_value)

    full_oracle = tmp_path / "full_oracle.json"
    _write_oracle(
        full_oracle,
        drawing_id,
        by_layer,
        geometry_scope="linear_segments_v1",
    )
    positive_oracle = tmp_path / "positive_oracle.json"
    _write_oracle(
        positive_oracle,
        drawing_id,
        {layer: by_layer.get(layer, set()) for layer in builder.WALL_LAYERS},
        geometry_scope=None,
    )
    contract = tmp_path / "SPEC.md"
    contract.write_text(
        "W1/W2 are owner-supplied positive layer anchors; object truth completeness is unknown.\n",
        encoding="utf-8",
    )

    result = builder.build_population(
        native_graph=graph,
        source_dwg=source,
        full_linear_oracle=full_oracle,
        positive_oracle=positive_oracle,
        label_contract=contract,
        out_dir=tmp_path / "out",
    )

    assert result["status"] == "PASS_WITH_DEFERRAL"
    assert result["reason_code"] == "LABEL_COMPLETENESS_UNKNOWN"
    assert result["qualified_linear_candidates"] == 3
    assert result["known_wall_layer_members"] == 1
    assert result["unlabeled_layer_members"] == 2
    assert result["object_positive_gold_segments"] == 0
    assert result["object_negative_gold_segments"] == 0
    assert result["object_unknown_segments"] == 3
    assert result["excluded_arc_chords"] == sum(
        segment["kind"] == "arc-chord" for segment in world["segments"]
    )
    model = json.loads((tmp_path / "out" / "detector_input.seg.json").read_text(encoding="utf-8"))
    assert set(model) == {"ir", "drawing_id", "units", "scale_mm_per_unit", "segments"}
    assert all(set(segment) == builder.SEGMENT_KEYS for segment in model["segments"])
    assert all(
        segment["layer"].startswith("L")
        and len(segment["layer"]) == 7
        and segment["label"] == "unknown"
        for segment in model["segments"]
    )
    truth = json.loads((tmp_path / "out" / "detector_truth.json").read_text(encoding="utf-8"))
    truth_by_id = {record["placed_uid"]: record for record in truth["records"]}
    model_by_id = {segment["handle"]: segment for segment in model["segments"]}
    for left_id, left_truth in truth_by_id.items():
        for right_id, right_truth in truth_by_id.items():
            assert (
                left_truth["source_layer"] == right_truth["source_layer"]
            ) == (
                model_by_id[left_id]["layer"] == model_by_id[right_id]["layer"]
            )
    assert result["layer_leakage_guard"]["source_layer_partition_preserved"] is True
    assert result["layer_leakage_guard"]["blank_layer_count"] == 0
    assert builder.WALL_LAYERS[0] not in json.dumps(model, ensure_ascii=False)
    assert truth["schema"] == "ariadne.e2.l0.detector_label_anchors.v1"
    assert truth["label_authority"] == "owner_layer_positive_only"
    assert truth["object_truth_completeness"] == "UNKNOWN"
    assert {record["object_label"] for record in truth["records"]} == {"UNKNOWN"}
    assert {record["layer_anchor"] for record in truth["records"]} == {
        "POSITIVE_UNLABELED",
        "UNKNOWN",
    }
    assert {record["placed_uid"] for record in truth["records"]} == {
        segment["handle"] for segment in model["segments"]
    }
    assert source.read_bytes() == b"immutable-dwg"


def test_build_population_quarantines_full_oracle_identity_drift(tmp_path: Path):
    source = tmp_path / "source.dwg"
    source.write_bytes(b"immutable-dwg")
    drawing_id = hashlib.sha256(source.read_bytes()).hexdigest()
    graph_value = _native_graph(drawing_id)
    graph = tmp_path / "full_native_graph.json"
    graph.write_text(json.dumps(graph_value), encoding="utf-8")
    _, by_layer = _world_and_ids(graph_value)

    full_oracle = tmp_path / "full_oracle.json"
    bad = {layer: set(ids) for layer, ids in by_layer.items()}
    bad.setdefault("N1", set()).add("f" * 64)
    _write_oracle(full_oracle, drawing_id, bad, geometry_scope="linear_segments_v1")
    positive_oracle = tmp_path / "positive_oracle.json"
    _write_oracle(
        positive_oracle,
        drawing_id,
        {layer: by_layer.get(layer, set()) for layer in builder.WALL_LAYERS},
        geometry_scope=None,
    )
    contract = tmp_path / "SPEC.md"
    contract.write_text("owner positive layer anchors only", encoding="utf-8")

    result = builder.build_population(
        native_graph=graph,
        source_dwg=source,
        full_linear_oracle=full_oracle,
        positive_oracle=positive_oracle,
        label_contract=contract,
        out_dir=tmp_path / "out",
    )

    assert result["status"] == "PASS_WITH_DEFERRAL"
    assert result["reason_code"] == "LABEL_COMPLETENESS_UNKNOWN"
    assert result["observation_reason_code"] == "DUAL_ORACLE_CONSENSUS_WITH_DISPUTED_SEGMENTS"
    assert result["qualified_linear_candidates"] == 3
    assert result["disputed_segments"]["native_only_count"] == 1
    assert result["disputed_segments"]["worldir_only_count"] == 0
    assert (tmp_path / "out" / "detector_input.seg.json").is_file()
    assert (tmp_path / "out" / "detector_truth.json").is_file()


def test_build_population_blocks_when_owner_wall_is_outside_consensus(tmp_path: Path):
    source = tmp_path / "source.dwg"
    source.write_bytes(b"immutable-dwg")
    drawing_id = hashlib.sha256(source.read_bytes()).hexdigest()
    graph_value = _native_graph(drawing_id)
    graph = tmp_path / "full_native_graph.json"
    graph.write_text(json.dumps(graph_value), encoding="utf-8")
    _, by_layer = _world_and_ids(graph_value)

    full_oracle = tmp_path / "full_oracle.json"
    missing_wall = {layer: set(ids) for layer, ids in by_layer.items()}
    missing_wall[builder.WALL_LAYERS[0]].clear()
    _write_oracle(
        full_oracle,
        drawing_id,
        missing_wall,
        geometry_scope="linear_segments_v1",
    )
    positive_oracle = tmp_path / "positive_oracle.json"
    _write_oracle(
        positive_oracle,
        drawing_id,
        {layer: by_layer.get(layer, set()) for layer in builder.WALL_LAYERS},
        geometry_scope=None,
    )
    contract = tmp_path / "SPEC.md"
    contract.write_text("complete binary owner labels", encoding="utf-8")

    result = builder.build_population(
        native_graph=graph,
        source_dwg=source,
        full_linear_oracle=full_oracle,
        positive_oracle=positive_oracle,
        label_contract=contract,
        out_dir=tmp_path / "out",
    )

    assert result["status"] == "BLOCKED"
    assert result["reason_code"] == "POPULATION_QUALIFICATION_FAILED"
    assert "dual-oracle consensus" in result["reason"]
    assert not (tmp_path / "out" / "detector_input.seg.json").exists()


def test_build_population_blocks_legacy_pass_oracle_bundle(tmp_path: Path):
    """The v1 authoritative oracle must never be promoted from legacy PASS data."""

    source = tmp_path / "source.dwg"
    source.write_bytes(b"immutable-dwg")
    drawing_id = hashlib.sha256(source.read_bytes()).hexdigest()
    graph_value = _native_graph(drawing_id)
    graph = tmp_path / "full_native_graph.json"
    graph.write_text(json.dumps(graph_value), encoding="utf-8")
    _, by_layer = _world_and_ids(graph_value)

    full_oracle = tmp_path / "full_oracle.json"
    _write_oracle(
        full_oracle,
        drawing_id,
        by_layer,
        geometry_scope="linear_segments_v1",
        legacy=True,
    )
    positive_oracle = tmp_path / "positive_oracle.json"
    _write_oracle(
        positive_oracle,
        drawing_id,
        {layer: by_layer.get(layer, set()) for layer in builder.WALL_LAYERS},
        geometry_scope="strict_layer_entities_v1",
        legacy=True,
    )
    contract = tmp_path / "SPEC.md"
    contract.write_text("complete binary owner labels", encoding="utf-8")

    result = builder.build_population(
        native_graph=graph,
        source_dwg=source,
        full_linear_oracle=full_oracle,
        positive_oracle=positive_oracle,
        label_contract=contract,
        out_dir=tmp_path / "out",
    )

    assert result["status"] == "BLOCKED"
    assert result["reason_code"] == "LEGACY_INCOMPATIBLE_TARGET_ORACLE"
    assert "OBSERVED" in result["reason"]
