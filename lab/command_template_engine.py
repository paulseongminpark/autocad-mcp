#!/usr/bin/env python
"""command_template_engine.py -- the rules of the governed command templates.

config/command_templates/ holds one file per template, named after its
template_id. A template fixes the EXACT command-token sequence that will run.
An agent never supplies a command string: it supplies a template_id (from the
closed registry) and values for a small number of pre-declared, typed argument
slots (enum / int_range / float_range / name_token / point2 / handle /
staged_path).
Every slot value passes a universal hostile-character gate (control chars,
quotes, semicolon, LISP parens) BEFORE its type-specific validator runs, and
`render_script()` builds the .scr line list token-by-token from
{"literal": ...} / {"slot": ...} steps -- there is no string-interpolation step
anywhere a slot value could smuggle an extra script line.

The host runs the templates (``cadctl.Cad().run_command_template``); this module
only loads and renders them for template_live_sweep and certify_headless_safe.
See docs/GOVERNED_COMMAND_TEMPLATES.md section 1 for the full threat model.
"""
from __future__ import annotations

import json
import re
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
    """Load + validate the governed command-template registry."""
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


# --------------------------------------------------------------------------- #
# Slot validation + rendering
# --------------------------------------------------------------------------- #
def _validate_slot_value(slot_def: dict, slot_name: str, value) -> str:
    """Validate one slot value against its declared type; return the exact
    token string that will be written into the .scr file."""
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
        # A 2D point answer for a "specify point" prompt, written as ONE .scr
        # line "x,y" (AutoCAD point prompts consume a single comma-joined line;
        # feeding coordinates as separate lines mis-lands on later prompts --
        # measured live on ARRAYPOLAR, headless_safe cert wave 1).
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
    """Render the fixed/slot command_sequence into a list of .scr tokens.

    Every token is either a template-fixed literal (author-controlled, never
    from agent input) or a validated slot value. `args` may only supply
    values for slots the template already declared in `command_sequence`;
    an extra key not backed by a declared slot is a hard UNKNOWN_ARG error
    (no smuggling extra script content through an unused arg)."""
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
            tokens.append(_validate_slot_value(slot_def, slot_name, value))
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
    """accoreconsole (UNICODE build) writes its console stream as UTF-16LE
    with no BOM -- measured live (Lane W5-TMPL): decoding as UTF-8 produces
    null-byte-interleaved mojibake. Falls back to utf-8 for any other tool's
    ASCII/UTF-8 captures if the byte stream doesn't look like UTF-16."""
    if not path.exists():
        return ""
    raw = path.read_bytes()
    if not raw:
        return ""
    # Heuristic: UTF-16LE ASCII-range text has a NUL every other byte.
    sample = raw[:200]
    nul_ratio = sample.count(b"\x00") / max(len(sample), 1)
    if nul_ratio > 0.3:
        try:
            return raw.decode("utf-16-le", errors="replace")
        except (UnicodeError, LookupError):
            pass
    return raw.decode("utf-8", errors="replace")
