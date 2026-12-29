from __future__ import annotations

import hashlib
from pathlib import Path
from typing import Any, Dict, Iterator, List, Optional, Tuple

WRITE_OP_MAP: Dict[str, str] = {
    "copy_from_drawing": "transform.database.copy_from",
}

KINDS = frozenset({"region", "surface", "nurbsurface", "solid3d", "body", "ole2frame"})
_PAPER = "*Paper_Space"


def ir_op_for(ent: Dict[str, Any]) -> Optional[Dict[str, Any]]:
    return None


def is_copied(ent: Dict[str, Any]) -> bool:
    geometry = ent.get("geometry") or {}
    kind = geometry.get("kind")
    return (kind in KINDS or geometry.get("redrawable") is False
            or (kind == "unsupported" and str(ent.get("class")).endswith("Surface")))


def _drawn(ir: Dict[str, Any], blocks: Dict[str, str]) -> Iterator[Tuple[Optional[str], Dict[str, Any]]]:
    names = {b.get("handle"): b.get("name")
             for b in (ir.get("symbol_tables") or {}).get("block_table_records") or []}
    for ent in ir.get("entities") or []:
        if ent.get("space") != "paper":
            yield "", ent
        elif str(names.get(ent.get("owner_handle"))).casefold() == _PAPER.casefold():
            yield _PAPER, ent
        else:
            yield None, ent
    for block in ir.get("block_definitions") or []:
        if block.get("name") in blocks:
            for ent in block.get("def_entities") or []:
                yield blocks[block["name"]], ent


def _unchanged(path: str, sha256: str) -> bool:
    try:
        with Path(path).open("rb") as fh:
            return hashlib.file_digest(fh, "sha256").hexdigest() == sha256.casefold()
    except OSError:
        return False


def copy_op(ir: Dict[str, Any], blocks: Dict[str, str]
            ) -> Tuple[Optional[Dict[str, Any]], List[Dict[str, Any]]]:
    source = ir.get("source") or {}
    path, sha256 = source.get("original_path"), source.get("sha256")
    groups: Dict[str, List[str]] = {}
    deferred: List[Dict[str, Any]] = []
    unchanged = None
    for target, ent in _drawn(ir, blocks):
        if not is_copied(ent):
            continue
        kind = ent["geometry"]["kind"]
        if unchanged is None:
            unchanged = bool(path and sha256) and _unchanged(path, sha256)
        reason = (
            "the IR does not name the drawing it was read from" if not path or not sha256
            else "its layout is not rebuilt" if target is None
            else "AutoCAD without a window does not read OLE data from a DXF file"
            if kind == "ole2frame" and path.casefold().endswith(".dxf")
            else None if unchanged else "the drawing it was read from is gone or has changed")
        if reason:
            deferred.append({"handle": ent.get("handle"), "kind": kind, "reason": reason})
        else:
            groups.setdefault(target, []).append(ent["handle"])
    if not groups:
        return None, deferred
    return {
        "step_id": "copies",
        "operation": "copy_from_drawing",
        "args": {"path": path, "sha256": sha256,
                 "objects": [{"block_name": name, "handles": handles}
                             for name, handles in groups.items()]},
    }, deferred
