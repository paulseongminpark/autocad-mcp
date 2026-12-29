#!/usr/bin/env python3
from __future__ import annotations

from typing import Any, Dict, Optional

WRITE_OP_MAP: Dict[str, str] = {
    "create_layer": "write.layer.create",
    "create_dimstyle": "write.dimstyle.create",
    "create_linetype": "write.linetype.create",
    "create_textstyle": "write.textstyle.create",
    "create_mlinestyle": "write.mlinestyle.create",
    "create_ucs": "write.ucs.create",
    "create_view": "write.view.create",
    "create_vport": "write.vport.create",
}


def ir_op_for(ent: Dict[str, Any]) -> Optional[Dict[str, Any]]:
    return None
