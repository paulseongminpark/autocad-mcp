#!/usr/bin/env python
from __future__ import annotations

import json
import re
import sys
from pathlib import Path

from places import ROOT

STAGING_DIR = ROOT / "staging"
TEMPLATES_DIR = ROOT / "config" / "command_templates"

_CONTROL_CHAR_RE = re.compile(r'[\x00-\x1f\x7f]')
_FORBIDDEN_CHARS = frozenset('\'"();')

_ALLOWED_WRITE_MODES = ("read", "write_copy")


class TemplateError(Exception):
    def __init__(self, code: str, message: str, details: dict | None = None):
        self.code = code
        self.message = message
        self.details = details or {}
        super().__init__(message)


def _reject_if_hostile(value: str, slot_name: str) -> None:
    if _CONTROL_CHAR_RE.search(value):
        raise TemplateError(
            "INJECTION_REJECTED",
            f"slot {slot_name!r} contains a control character",
            {"slot": slot_name},
        )
    if any(ch in _FORBIDDEN_CHARS for ch in value):
        raise TemplateError(
            "INJECTION_REJECTED",
            f"slot {slot_name!r} contains a forbidden character (quote/semicolon/paren)",
            {"slot": slot_name},
        )


def load_templates(folder: Path | str = TEMPLATES_DIR) -> dict:
    by_id: dict[str, dict] = {}
    for path in sorted(Path(folder).glob("*.json")):
        template = json.loads(path.read_text(encoding="utf-8-sig"))
        tid = template["template_id"]
        if tid != path.stem:
            raise TemplateError(
                "INVALID_TEMPLATE_REGISTRY", f"{path.name} declares the template {tid!r}",
                {"template_id": tid, "source": path.name},
            )
        allowed = template.get("write_mode", {}).get("allowed", [])
        bad = [m for m in allowed if m not in _ALLOWED_WRITE_MODES]
        if bad:
            raise TemplateError(
                "INVALID_TEMPLATE_REGISTRY",
                f"template {tid!r} declares disallowed write_mode(s) {bad!r} "
                f"(only {_ALLOWED_WRITE_MODES} permitted)",
                {"template_id": tid, "source": path.name},
            )
        by_id[tid] = template
    return by_id


def _validate_slot_value(slot_def: dict, slot_name: str, value) -> str:
    stype = slot_def["type"]

    if stype == "enum":
        sval = str(value)
        _reject_if_hostile(sval, slot_name)
        if sval not in slot_def["values"]:
            raise TemplateError(
                "VALIDATION_ERROR",
                f"slot {slot_name!r} value {value!r} not in {slot_def['values']!r}",
                {"slot": slot_name},
            )
        return sval

    if stype in ("int_range", "float_range"):
        try:
            num = int(value) if stype == "int_range" else float(value)
        except (TypeError, ValueError):
            raise TemplateError(
                "VALIDATION_ERROR",
                f"slot {slot_name!r} value {value!r} is not numeric ({stype})",
                {"slot": slot_name},
            )
        lo, hi = slot_def["min"], slot_def["max"]
        if not (lo <= num <= hi):
            raise TemplateError(
                "VALIDATION_ERROR",
                f"slot {slot_name!r} value {num} out of range [{lo}, {hi}]",
                {"slot": slot_name},
            )
        return str(num)

    if stype == "name_token":
        sval = str(value)
        _reject_if_hostile(sval, slot_name)
        if not re.fullmatch(r'[A-Za-z0-9_\-]{1,255}', sval):
            raise TemplateError(
                "VALIDATION_ERROR",
                f"slot {slot_name!r} value {value!r} is not a safe name token "
                r"(must match [A-Za-z0-9_-]{1,255})",
                {"slot": slot_name},
            )
        return sval

    if stype == "handle":
        sval = str(value)
        if not re.fullmatch(r'[0-9A-Fa-f]{1,16}', sval):
            raise TemplateError(
                "VALIDATION_ERROR",
                f"slot {slot_name!r} value {value!r} is not an entity handle",
                {"slot": slot_name},
            )
        return f'(handent "{sval}")'

    if stype == "point2":
        sval = str(value)
        _reject_if_hostile(sval, slot_name)
        parts = sval.split(",")
        if len(parts) != 2:
            raise TemplateError(
                "VALIDATION_ERROR",
                f"slot {slot_name!r} value {value!r} is not an 'x,y' point pair",
                {"slot": slot_name},
            )
        try:
            nums = [float(p) for p in parts]
        except ValueError:
            raise TemplateError(
                "VALIDATION_ERROR",
                f"slot {slot_name!r} point components {value!r} are not numeric",
                {"slot": slot_name},
            )
        lo, hi = slot_def.get("min", -1e12), slot_def.get("max", 1e12)
        for num in nums:
            if not (lo <= num <= hi):
                raise TemplateError(
                    "VALIDATION_ERROR",
                    f"slot {slot_name!r} point component {num} out of range [{lo}, {hi}]",
                    {"slot": slot_name},
                )
        return f"{nums[0]},{nums[1]}"

    if stype == "staged_path":
        sval = str(value)
        _reject_if_hostile(sval, slot_name)
        p = Path(sval).resolve()
        staging_root = STAGING_DIR.resolve()
        try:
            p.relative_to(staging_root)
        except ValueError:
            raise TemplateError(
                "VALIDATION_ERROR",
                f"slot {slot_name!r} path {value!r} escapes staging/ (must resolve inside {staging_root})",
                {"slot": slot_name},
            )
        return str(p).replace("\\", "/")

    raise TemplateError(
        "INVALID_TEMPLATE_REGISTRY",
        f"slot {slot_name!r} declares unknown type {stype!r}",
        {"slot": slot_name},
    )


def render_script(template: dict, args: dict) -> list[str]:
    slots = template.get("slots", {})
    used_slots: set[str] = set()
    tokens: list[str] = []
    for step in template["command_sequence"]:
        if "literal" in step:
            tokens.append(step["literal"])
        elif "slot" in step:
            slot_name = step["slot"]
            slot_def = slots.get(slot_name)
            if slot_def is None:
                raise TemplateError(
                    "INVALID_TEMPLATE_REGISTRY",
                    f"command_sequence references undeclared slot {slot_name!r}",
                )
            used_slots.add(slot_name)
            if slot_name in args:
                value = args[slot_name]
            elif "default" in slot_def:
                value = slot_def["default"]
            else:
                raise TemplateError(
                    "MISSING_ARG",
                    f"required slot {slot_name!r} not supplied and has no default",
                    {"slot": slot_name},
                )
            token = _validate_slot_value(slot_def, slot_name, value)
            tokens.append(f"_{token}" if slot_def["type"] == "enum" else token)
        else:
            raise TemplateError(
                "INVALID_TEMPLATE_REGISTRY",
                f"command_sequence step {step!r} has neither 'literal' nor 'slot'",
            )
    extra = set(args) - used_slots
    if extra:
        raise TemplateError(
            "UNKNOWN_ARG",
            f"args contain slot(s) not referenced by this template's command_sequence: {sorted(extra)}",
            {"extra_args": sorted(extra)},
        )
    return tokens


def _read_accoreconsole_stdout(path: Path) -> str:
    if not path.exists():
        return ""
    raw = path.read_bytes()
    if not raw:
        return ""
    sample = raw[:200]
    nul_ratio = sample.count(b"\x00") / max(len(sample), 1)
    if nul_ratio > 0.3:
        try:
            return raw.decode("utf-16-le", errors="replace")
        except (UnicodeError, LookupError):
            pass
    return raw.decode("utf-8", errors="replace")


if __name__ == "__main__":
    sys.exit("command_template_engine.py is only a library; use: autocad-mcp template --template-id <id> --dwg <drawing> --slots-json <json>")
