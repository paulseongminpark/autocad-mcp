from __future__ import annotations

from typing import Any, Dict, List, Optional

NOT_REBUILDABLE = "BLOCKED: MLINESTYLE_NOT_REBUILDABLE"
CUT = "BLOCKED: MLINE_CUTS_NOT_IN_IR"
STYLE_FIELDS = (
    "description", "elements", "filled", "fill_color_index", "fill_true_color",
    "show_miters", "start_angle", "end_angle",
    "start_square_cap", "start_round_cap", "start_inner_arcs",
    "end_square_cap", "end_round_cap", "end_inner_arcs",
)
_BUILT_IN_LINETYPES = frozenset({"bylayer", "byblock", "continuous"})


def _table(ir: Dict[str, Any], name: str) -> List[Dict[str, Any]]:
    return [r for r in ((ir.get("symbol_tables") or {}).get(name) or []) if isinstance(r, dict)]


def reason(g: Dict[str, Any]) -> str:
    return CUT if g.get("redrawable") is False else NOT_REBUILDABLE


def line_args(g: Dict[str, Any]) -> Optional[Dict[str, Any]]:
    points = [v.get("point") if isinstance(v, dict) else v for v in (g.get("vertices") or [])]
    if not g.get("style") or len(points) < 2 or g.get("redrawable") is False:
        return None
    return {
        "points": points,
        "closed": bool(g.get("closed")),
        "scale": g.get("style_scale", 1.0),
        "style": g["style"],
        "justification": g.get("justification", 0),
        "normal": g.get("normal", [0.0, 0.0, 1.0]),
        "start_caps": g.get("start_caps", True),
        "end_caps": g.get("end_caps", True),
    }


def style_ops(ir: Dict[str, Any]) -> List[Dict[str, Any]]:
    styles = _table(ir, "mline_styles")
    used = {str(e.get("linetype") or "").casefold() for s in styles for e in s.get("elements") or []}
    linetypes = [r for r in _table(ir, "linetypes")
                 if str(r.get("name") or "").casefold() in used - _BUILT_IN_LINETYPES]
    ops = [{"operation": "create_linetype",
            "args": {k: r[k] for k in ("name", "description", "dash_lengths") if k in r}}
           for r in linetypes]
    ops += [{"operation": "create_mlinestyle",
             "args": {"name": s["name"], **{k: s[k] for k in STYLE_FIELDS if k in s}}}
            for s in styles]
    return [{"step_id": "ms%d" % i, **op} for i, op in enumerate(ops)]
