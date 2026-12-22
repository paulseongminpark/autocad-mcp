#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
patch_ops -- which native write operation regenerates each IR entity, by family.

Family modules (each owns a DISJOINT op_id / native_op / IR-kind slice):
    entities.py -- entity write ops (line/circle/arc/text/polyline/dimension/...)
    blocks.py   -- block / insert / BTR ops
    tables.py   -- symbol-table ops (layer/linetype/dimstyle/textstyle)
    db.py       -- database / transform ops

Each family module exports:
    WRITE_OP_MAP: Dict[str, str]
        patch op id -> native ObjectARX write op (only entries with a live
        native handler; everything else is not_implemented, no-fake-success).
    ir_op_for(ent) -> Optional[Dict[str, Any]]
        one IR entity -> a cad_patch operation, or None if not this family's
        kind.

This package aggregates the four modules into one NATIVE_WRITE_OP_MAP and
dispatches ir_op_for across all families for ir_to_patch.py.
"""
from __future__ import annotations

from typing import Any, Dict, Optional

from . import blocks, db, entities, tables

_FAMILIES = (entities, blocks, tables, db)

NATIVE_WRITE_OP_MAP: Dict[str, str] = {
    **entities.WRITE_OP_MAP,
    **blocks.WRITE_OP_MAP,
    **tables.WRITE_OP_MAP,
    **db.WRITE_OP_MAP,
}


def ir_op_for(ent: Dict[str, Any]) -> Optional[Dict[str, Any]]:
    """Map one IR entity to a cad_patch operation, trying each family in turn.

    Mirrors the pre-split ir_to_patch._op_for if-chain (line/circle/
    block_reference/text/polyline/dimension), now spread across families.
    """
    for fam in _FAMILIES:
        op = fam.ir_op_for(ent)
        if op is not None:
            return op
    return None
