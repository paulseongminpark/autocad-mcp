from __future__ import annotations

from typing import Any, Dict, List


def rows_of(block: Dict[str, Any]) -> List[Dict[str, Any]]:
    rows = block.get("rows")
    if rows is None:
        rows = block.get("items")
    return rows if isinstance(rows, list) else []
