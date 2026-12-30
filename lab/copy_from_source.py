#!/usr/bin/env python3
from __future__ import annotations

import json
import sys

import places
import patch_engine
from patch_ops import copies


def build_patch(ir: dict, rebuilt_dwg: str) -> tuple:
    names = {b["name"]: b["name"] for b in ir.get("block_definitions") or []}
    op, deferred = copies.copy_op(ir, names)
    patch = {
        "schema": "autocad_mcp.cad_patch.v1",
        "patch_id": "copy_from_source",
        "title": "objects copied from the source drawing",
        "source_agent": "copy_from_source",
        "target_dwg": {"original_path": rebuilt_dwg, "staged_path": "staged_input.dwg"},
        "operations": [op] if op else [],
        "postconditions": [{"subject": "entity_count", "op": "delta_ge", "value": 0}],
        "policy": {"staged_copy": True, "write_mode": "write_copy"},
    }
    return patch, deferred


def main(ir_path: str, rebuilt_dwg: str, out_dir: str) -> int:
    with open(ir_path, encoding="utf-8-sig") as fh:
        patch, deferred = build_patch(json.load(fh), rebuilt_dwg)
    if not patch["operations"]:
        print(json.dumps({"status": "nothing_to_copy", "deferred": deferred}, ensure_ascii=False))
        return 0 if not deferred else 1
    result = patch_engine.apply_staged(patch, rebuilt_dwg, out_dir)
    print(json.dumps({"status": result.get("status"), "reason": result.get("reason"),
                      "objects": sum(len(g["handles"]) for g in patch["operations"][0]["args"]["objects"]),
                      "deferred": deferred}, ensure_ascii=False))
    return 0 if result.get("status") == "ok" and not deferred else 1


if __name__ == "__main__":
    sys.exit(main(*sys.argv[1:4]))
