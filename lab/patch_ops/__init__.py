#!/usr/bin/env python3
from __future__ import annotations

from typing import Any, Dict, Optional

from . import blocks, copies, db, entities, mlines, tables

_FAMILIES = (entities, blocks, tables, db, copies)

NATIVE_WRITE_OP_MAP: Dict[str, str] = {
    **entities.WRITE_OP_MAP,
    **blocks.WRITE_OP_MAP,
    **tables.WRITE_OP_MAP,
    **db.WRITE_OP_MAP,
    **copies.WRITE_OP_MAP,
}


def ir_op_for(ent: Dict[str, Any]) -> Optional[Dict[str, Any]]:
    for fam in _FAMILIES:
        op = fam.ir_op_for(ent)
        if op is not None:
            return op
    return None
