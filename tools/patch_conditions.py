from __future__ import annotations

import operator
from typing import Any, Callable, Dict, Iterable, List, Optional, Tuple

PASS = "pass"
FAIL = "fail"
NOT_EVALUATED = "not_evaluated"

_COMPARE = {"eq": operator.eq, "ne": operator.ne, "gt": operator.gt,
            "ge": operator.ge, "lt": operator.lt, "le": operator.le}
_DELTA = {"delta_eq": operator.eq, "delta_ge": operator.ge}
_EXISTENCE = {"exists": True, "not_exists": False}
OPS = frozenset(_COMPARE) | frozenset(_DELTA) | frozenset(_EXISTENCE)

_BY_TYPE = "entity_count_by_type."
_TABLE_BY_SUBJECT = {
    "layer_exists": "layers",
    "linetype_exists": "linetypes",
    "textstyle_exists": "text_styles",
    "dimstyle_exists": "dim_styles",
    "ucs_exists": "ucs",
    "view_exists": "views",
    "vport_exists": "viewports",
    "block_exists": "block_table_records",
}


class _Unmeasurable(Exception):
    pass


def _dicts(items: Any) -> Iterable[Dict[str, Any]]:
    return (item for item in items or [] if isinstance(item, dict))


def _section(owner: Dict[str, Any], key: str) -> List[Any]:
    section = owner.get(key)
    if not isinstance(section, list):
        raise _Unmeasurable("the drawing IR has no %s section" % key)
    return section


def _count_reader(subject: str) -> Optional[Callable[[Dict[str, Any]], int]]:
    if subject == "entity_count":
        return lambda ir: len(_section(ir, "entities"))
    if subject == "block_count":
        return lambda ir: len(_section(ir, "block_definitions"))
    dxf_name = subject[len(_BY_TYPE):].strip().upper() if subject.startswith(_BY_TYPE) else ""
    if dxf_name:
        return lambda ir: sum(str(entity.get("dxf_name")).upper() == dxf_name
                              for entity in _dicts(_section(ir, "entities")))
    return None


def _handle_key(handle: Any) -> str:
    return str(handle).strip().upper().lstrip("0")


def _has_handle(ir: Dict[str, Any], handle: str) -> bool:
    tables = ir.get("symbol_tables") or {}
    definitions = list(_dicts(ir.get("block_definitions")))
    groups = [_section(ir, "entities"), definitions, ir.get("block_references"),
              ir.get("layouts"), ir.get("xrecords"), ir.get("xrefs")]
    groups.extend(tables.values())
    groups.extend(definition.get("entities") for definition in definitions)
    wanted = _handle_key(handle)
    return any(record.get("handle") is not None and _handle_key(record["handle"]) == wanted
               for group in groups if isinstance(group, list) for record in _dicts(group))


def _has_name(ir: Dict[str, Any], table: str, name: str) -> bool:
    records = _section(ir.get("symbol_tables") or {}, table)
    return any(str(record.get("name")).casefold() == name.strip().casefold()
               for record in _dicts(records))


def _existence_reader(subject: str) -> Optional[Callable[[Dict[str, Any], str], bool]]:
    if subject == "handle_exists":
        return _has_handle
    table = _TABLE_BY_SUBJECT.get(subject)
    return (lambda ir, name: _has_name(ir, table, name)) if table else None


def _is_number(value: Any) -> bool:
    return isinstance(value, (int, float)) and not isinstance(value, bool)


def problem(condition: Dict[str, Any], *, precondition: bool) -> Optional[str]:
    subject, op, value = condition.get("subject"), condition.get("op"), condition.get("value")
    if _count_reader(subject) is not None:
        if op in _DELTA and precondition:
            return ("%s %s compares after with before, and a precondition only has before"
                    % (subject, op))
        if op in _EXISTENCE:
            return None
        if not _is_number(value):
            return "%s %s needs a number, got %r" % (subject, op, value)
        return None
    if _existence_reader(subject) is not None:
        if op not in _EXISTENCE:
            return "%s takes exists or not_exists, got %s" % (subject, op)
        if not isinstance(value, str) or not value.strip():
            return "%s needs the name or handle to look for in value, got %r" % (subject, value)
        return None
    return ("unknown subject %r (known: entity_count, %s<TYPE>, block_count, handle_exists, %s)"
            % (subject, _BY_TYPE, ", ".join(sorted(_TABLE_BY_SUBJECT))))


def _measure(condition: Dict[str, Any], pre_ir: Optional[Dict[str, Any]],
             current_ir: Optional[Dict[str, Any]]) -> Tuple[Dict[str, Any], bool]:
    subject, op, value = condition["subject"], condition["op"], condition.get("value")
    if current_ir is None or (op in _DELTA and pre_ir is None):
        raise _Unmeasurable("no IR to compare with (inspect skipped or failed)")
    count = _count_reader(subject)
    if count is None:
        actual: Any = _existence_reader(subject)(current_ir, value)
        return {"expected": _EXISTENCE[op], "actual": actual}, actual is _EXISTENCE[op]
    after = count(current_ir)
    if op in _DELTA:
        before = count(pre_ir)
        return ({"expected": value, "actual": after - before, "before": before, "after": after},
                _DELTA[op](after - before, value))
    if op in _EXISTENCE:
        return {"expected": _EXISTENCE[op], "actual": after > 0}, (after > 0) is _EXISTENCE[op]
    return {"expected": value, "actual": after}, _COMPARE[op](after, value)


def evaluate(conditions: Any, *, pre_ir: Optional[Dict[str, Any]],
             current_ir: Optional[Dict[str, Any]]) -> List[Dict[str, Any]]:
    out = []
    for index, condition in enumerate(conditions or []):
        record = {"index": index, "subject": condition["subject"], "op": condition["op"]}
        if "value" in condition:
            record["value"] = condition["value"]
        try:
            measured, holds = _measure(condition, pre_ir, current_ir)
            record.update(measured, status=PASS if holds else FAIL)
        except _Unmeasurable as exc:
            record.update(status=NOT_EVALUATED, reason=str(exc))
        out.append(record)
    return out


def with_status(records: Iterable[Dict[str, Any]], status: str) -> List[Dict[str, Any]]:
    return [record for record in records if record["status"] == status]


def describe(records: Iterable[Dict[str, Any]]) -> str:
    parts = []
    for r in records:
        text = " ".join(str(p) for p in (r["subject"], r["op"], r.get("value")) if p is not None)
        parts.append("%s (%s)" % (text, r["reason"] if r["status"] == NOT_EVALUATED
                                  else "actual %s" % r["actual"]))
    return "; ".join(parts)
