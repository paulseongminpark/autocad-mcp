#!/usr/bin/env python3
from __future__ import annotations

import argparse
import json
import os
import sys
from typing import Any, Dict, List, Optional, Tuple

_JSON_ENCODING = "utf-8-sig"

SCHEMA_ID = "autocad_mcp.extraction_coverage.v1"
IR_SCHEMA_ID = "autocad_mcp.dwg_graph_ir.v1"

ALL_KNOWN_KINDS: Tuple[str, ...] = (
    "line", "polyline", "lwpolyline", "arc", "circle", "ellipse", "spline",
    "point", "text", "mtext", "block_reference", "attribute", "dimension",
    "leader", "hatch", "solid", "region", "viewport", "ray", "xline",
    "proxy", "unsupported",
)

ANCHOR_FIELDS_BY_KIND: Dict[str, Tuple[str, ...]] = {
    "line": ("start", "end"),
    "polyline": ("vertices",),
    "lwpolyline": ("vertices",),
    "arc": ("center",),
    "circle": ("center",),
    "block_reference": ("position",),
    "text": ("position",),
    "spline": ("control_points",),
    "hatch": ("loops",),
}

STATUS_FULL = "full"
STATUS_PARTIAL = "partial"
STATUS_EMPTY = "empty"

_SAMPLE_HANDLES_LIMIT = 5


def load_ir(path) -> Dict[str, Any]:
    with open(path, "r", encoding=_JSON_ENCODING) as fh:
        return json.load(fh)


def _has_value(geom: Dict[str, Any], field: str) -> bool:
    return bool(geom.get(field))


def classify_entity(entity: Dict[str, Any]) -> str:
    geom = entity.get("geometry") if isinstance(entity, dict) else None
    if not isinstance(geom, dict):
        return STATUS_EMPTY
    kind = geom.get("kind") or "unsupported"
    required = ANCHOR_FIELDS_BY_KIND.get(kind, ())
    if not required:
        return STATUS_EMPTY
    present = [f for f in required if _has_value(geom, f)]
    if len(present) == len(required):
        return STATUS_FULL
    if present:
        return STATUS_PARTIAL
    return STATUS_EMPTY


def _bucket_status(counts: Dict[str, int]) -> str:
    total = counts[STATUS_FULL] + counts[STATUS_PARTIAL] + counts[STATUS_EMPTY]
    if total == 0:
        return STATUS_EMPTY
    if counts[STATUS_FULL] == total:
        return STATUS_FULL
    if counts[STATUS_EMPTY] == total:
        return STATUS_EMPTY
    return STATUS_PARTIAL


def build_report(ir: Dict[str, Any], source_path: Optional[str] = None) -> Dict[str, Any]:
    entities = ir.get("entities")
    entities = entities if isinstance(entities, list) else []

    by_kind: Dict[str, List[Dict[str, Any]]] = {}
    for ent in entities:
        geom = ent.get("geometry") if isinstance(ent, dict) else None
        kind = (geom or {}).get("kind") or "unsupported"
        by_kind.setdefault(kind, []).append(ent)

    buckets: Dict[str, Dict[str, Any]] = {}
    total_counts = {STATUS_FULL: 0, STATUS_PARTIAL: 0, STATUS_EMPTY: 0}

    for kind in sorted(by_kind):
        ents = by_kind[kind]
        counts = {STATUS_FULL: 0, STATUS_PARTIAL: 0, STATUS_EMPTY: 0}
        incomplete_handles: List[str] = []
        for ent in ents:
            status = classify_entity(ent)
            counts[status] += 1
            total_counts[status] += 1
            if status != STATUS_FULL and len(incomplete_handles) < _SAMPLE_HANDLES_LIMIT:
                handle = ent.get("handle") if isinstance(ent, dict) else None
                if handle:
                    incomplete_handles.append(str(handle))
        buckets[kind] = {
            "kind": kind,
            "count": len(ents),
            "full": counts[STATUS_FULL],
            "partial": counts[STATUS_PARTIAL],
            "empty": counts[STATUS_EMPTY],
            "status": _bucket_status(counts),
            "anchor_fields": list(ANCHOR_FIELDS_BY_KIND.get(kind, ())),
            "sample_incomplete_handles": incomplete_handles,
        }

    diagnostics = ir.get("diagnostics") or {}
    reported_entity_count = diagnostics.get("entity_count")

    unrecognized_kinds = sorted(k for k in buckets if k not in ALL_KNOWN_KINDS)

    return {
        "schema": SCHEMA_ID,
        "generated_from": "lab/extraction_coverage.py",
        "source_ir": source_path,
        "ir_schema": ir.get("schema"),
        "entity_count": len(entities),
        "diagnostics_entity_count_match": (
            reported_entity_count is None or reported_entity_count == len(entities)
        ),
        "unrecognized_kinds": unrecognized_kinds,
        "buckets": buckets,
        "totals": {
            "kinds_seen": len(buckets),
            "full": total_counts[STATUS_FULL],
            "partial": total_counts[STATUS_PARTIAL],
            "empty": total_counts[STATUS_EMPTY],
            "kinds_full": sorted(k for k, b in buckets.items() if b["status"] == STATUS_FULL),
            "kinds_partial": sorted(k for k, b in buckets.items() if b["status"] == STATUS_PARTIAL),
            "kinds_empty": sorted(k for k, b in buckets.items() if b["status"] == STATUS_EMPTY),
        },
    }


def write_report(report: Dict[str, Any], path) -> str:
    parent = os.path.dirname(os.path.abspath(path))
    if parent and not os.path.isdir(parent):
        os.makedirs(parent, exist_ok=True)
    with open(path, "w", encoding="utf-8") as fh:
        fh.write(json.dumps(report, ensure_ascii=False, indent=2))
        fh.write("\n")
    return str(path)


def main(argv: Optional[List[str]] = None) -> int:
    parser = argparse.ArgumentParser(
        description="Bucket a dwg_graph_ir.v1 IR by geometry.kind; report "
                     "FULL/PARTIAL/EMPTY geometry coverage per kind."
    )
    parser.add_argument("ir_path", help="Path to a dwg_graph_ir.v1 JSON document")
    parser.add_argument("--out", help="Optional path to also write the report JSON")
    args = parser.parse_args(argv)

    try:
        ir = load_ir(args.ir_path)
    except (OSError, json.JSONDecodeError) as exc:
        print("error: failed to load %s: %s" % (args.ir_path, exc), file=sys.stderr)
        return 1

    report = build_report(ir, source_path=str(args.ir_path))
    text = json.dumps(report, ensure_ascii=False, indent=2)

    if args.out:
        write_report(report, args.out)

    print(text)
    return 0


if __name__ == "__main__":
    sys.exit(main())
