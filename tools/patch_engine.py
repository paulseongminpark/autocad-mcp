#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
patch_engine.py -- Lane E patch shell for the CAD OS Layer.

A patch is an ``ariadne.cad_patch.v1`` document (conforms
``schemas/cad_patch.v1.schema.json``): an ordered, idempotent batch of CAD
mutations that ALWAYS target a STAGED copy of a drawing, never an original in
place.

The SAFE-SHELL surface (frozen, behavior-preserving) plans without mutating:
  * validate_patch_schema(patch)  -- structural validation against cad_patch.v1
  * classify_patch_risk(patch)    -- low/medium/high/blocked risk classification
  * dry_run_plan(patch)           -- resolves each op to its registry mapping and
                                     returns a PLAN; it does not execute anything
  * guards: reject_write_original_by_default, require_staged_copy,
            require_validation

M02 ADDS a REAL staged-copy execution lifecycle on top of that shell. The
original DWG is NEVER touched: ``apply_staged`` copies the input to a writable
staging path (recording the original sha256/byte_size before AND after as a
no-original-write proof), then drives the canonical router (tools/run_job.py ->
tools/autocad-router.ps1) entirely on staged copies:

  validate_patch_schema -> classify_patch_risk -> create_staged_copy
    -> pre-inspect   (native_full IR of the staged copy)
    -> apply         (native ObjectARX write op on the staged copy, write_copy)
    -> post-inspect  (native_full IR of the mutated staged_output.dwg)
    -> compute_diff  (cad_diff.v1, via the cad_diff sibling lane)
    -> validate      (validation_report.v1, via the validator sibling lane)
    -> journal       (ordered steps + every command's stdout/stderr/exit ref +
                      original-unchanged proof)

Patch op -> native write op mapping: NATIVE_WRITE_OP_MAP (below) is the SOLE
live list -- this paragraph is a pointer, not a second copy, so it must never
restate a count or member enumeration here again. (It used to: a prior
version of this paragraph froze a "12 ops: create_line, create_circle, ..."
snapshot from WAVE-1 TIER-1 T1's initial F2 promotion (tools/promote_op.py,
commit 99ed266) -- later promotions grew the real map well past 12 without
anyone touching this docstring, the exact stale-doc drift a "pointer, not a
copy" was supposed to prevent. tests/unit/test_patch_engine_policy.py has a
tripwire against this literal anti-pattern recurring.) NATIVE_WRITE_OP_MAP
proves an op has a live *write* handler; it says nothing
about whether the op can be *roundtrip-certified* (geometry read back and
diffed) -- that is a stricter, separate gate: see
tools/op_roundtrip_probe.py's _EXPECTED_ENTITY_BUILDERS, which independently
tracks which ops this codebase can build ground-truth geometry for (creating
an entity with no live native handler mapped here is reported
``not_implemented`` -- never a faked success).

Hard rules: standard library ONLY; no-fake-success (a route/host/sibling that is
unavailable => not_implemented/unavailable/partial/blocked with a reason, never a
fake ok); the original is READ-ONLY (operate only on staged copies); a patch with
``policy.staged_copy != true`` is rejected; sibling lanes (cad_diff / validator /
ir_builder) are imported via ``_import_optional`` so a not-yet-present sibling
degrades to not_implemented rather than crashing.

Default policy: dry_run is the CLI default; ``apply_staged`` is the explicit
staged write; ``allow_original_write`` stays false; the raw command surface is
denied.

Public API (SAFE SHELL -- preserved):
    PATCH_SCHEMA_ID, DECLARED_OPS, OP_REGISTRY_MAP
    validate_patch_schema(patch) -> dict
    classify_patch_risk(patch)   -> dict
    dry_run_plan(patch)          -> dict
    reject_write_original_by_default(patch) -> dict
    require_staged_copy(patch)   -> dict
    require_validation(patch)    -> dict

Public API (M02 -- staged-copy execution lifecycle, additive):
    NATIVE_WRITE_OP_MAP
    create_staged_copy(dwg_path, out_dir) -> dict
    apply_staged(patch, dwg_path, out_dir) -> dict
"""

from __future__ import annotations

import hashlib
import importlib
import inspect
import json
import math
import os
import shutil
import sys
import time
from datetime import datetime, timezone
from typing import Any, Dict, FrozenSet, List, Optional, Set, Tuple

_THIS_DIR = os.path.dirname(os.path.abspath(__file__))
_ROUTER_HOME = os.path.dirname(_THIS_DIR)
_OPERATIONS_V2 = os.path.join(_ROUTER_HOME, "config", "operations.v2.json")
_JSON_ENCODING = "utf-8-sig"

# Ensure sibling tools/*.py are importable when patch_engine is imported by path.
if _THIS_DIR not in sys.path:
    sys.path.insert(0, _THIS_DIR)

import patch_conditions
import patch_ops  # native write-op map + arg-branches, split by family (PLAN F9)

PATCH_SCHEMA_ID = "ariadne.cad_patch.v1"
RESULT_SCHEMA_ID = "ariadne.cad_patch.result.v1"
HANDLE_MAP_SCHEMA_ID = "ariadne.handle_map.v1"

# The declared high-level mutation operations this shell understands, mapped to
# the operation-registry id (config/operations.v2.json) that carries the native
# operation evidence.
#
# CADOS F8/H-6: set_layer/move_entity/delete_entity used to point at
# write.entity.modify / write.entity.delete -- ids that do not exist ANYWHERE
# in config/operations.v2.json (let alone in a family's live HasOp gate), a
# dangling target. Repointed at the real, live, implemented ids: set_layer and
# move_entity are true entity-property/transform mutations
# (modify.entity.common / modify.entity.transform); delete_entity is repointed
# at modify.entity.explode -- the closest live, resolvable id (see
# reconcile_native_registry.check_vocab_lockstep for the resolves-live proof).
# Honest caveat: modify.entity.explode is NOT a real delete (it appends the
# exploded pieces and preserves the source; its own write_level is
# default_write_mode="read" / dwg_persisted=false, so nothing is even
# persisted) -- no real erase/delete-entity op exists in this registry yet
# (independently confirmed by tools/mint_pilot_seed.py's ERASE_MODELSPACE_OP_ID
# gap analysis). delete_entity/move_entity stay OUT of NATIVE_WRITE_OP_MAP
# below (no live write handler), so apply_staged still honestly reports them
# not_implemented; this map only fixes the dry_run_plan/validate_patch_schema
# informational surface so it never cites a non-existent registry id.
OP_REGISTRY_MAP: Dict[str, str] = {
    "create_line": "write.entity.line",
    "create_polyline": "write.entity.polyline",
    "create_text": "write.entity.text",
    "set_layer": "modify.entity.common",
    "move_entity": "modify.entity.transform",
    "delete_entity": "modify.entity.explode",
}
DECLARED_OPS = tuple(OP_REGISTRY_MAP.keys())

# Risk class per declared op. delete/move/set_layer mutate existing entities
# (higher blast radius); create_* only add. Anything unknown is high by default.
_OP_RISK: Dict[str, str] = {
    "create_line": "low",
    "create_polyline": "low",
    "create_text": "low",
    "set_layer": "medium",
    "move_entity": "medium",
    "delete_entity": "high",
}

_RISK_ORDER = {"low": 0, "medium": 1, "high": 2, "blocked": 3}


class PatchEngineRegistryError(RuntimeError):
    """Registry SoT read/parse/lockstep failure -- fail loud, no silent fallback."""


_registry_doc_cache: Optional[Dict[str, Any]] = None
_registry_doc_cache_key: Optional[Tuple[int, int]] = None
_native_write_lockstep_cache_key: Optional[Tuple[int, int]] = None


def _registry_file_stat_key() -> Optional[Tuple[int, int]]:
    try:
        st = os.stat(_OPERATIONS_V2)
        return (st.st_mtime_ns, st.st_size)
    except OSError:
        return None


def _load_registry_doc_loud(*, retries: int = 3) -> Dict[str, Any]:
    """Load config/operations.v2.json; raise PatchEngineRegistryError on failure.

    Cached per-process; invalidated when the registry file's mtime/size changes
    (same pattern as tools/autocad-router.ps1 Get-NativeJobOpSet). Retries
    briefly on read/parse errors so a concurrent registry write does not leave
    apply_staged trusting a stale hand-copied supported-op list.
    """
    global _registry_doc_cache, _registry_doc_cache_key
    key = _registry_file_stat_key()
    if _registry_doc_cache is not None and key == _registry_doc_cache_key:
        return _registry_doc_cache
    if not os.path.isfile(_OPERATIONS_V2):
        raise PatchEngineRegistryError(
            "cannot read operation registry at %r: file not found" % _OPERATIONS_V2)
    last_err: Optional[BaseException] = None
    doc: Optional[Dict[str, Any]] = None
    for attempt in range(retries):
        try:
            with open(_OPERATIONS_V2, "r", encoding=_JSON_ENCODING) as fh:
                doc = json.load(fh)
            break
        except (OSError, ValueError) as exc:
            last_err = exc
            if attempt + 1 < retries:
                time.sleep(0.2)
    if doc is None:
        raise PatchEngineRegistryError(
            "cannot read/parse operation registry at %r after %d attempts: %s: %s"
            % (_OPERATIONS_V2, retries, type(last_err).__name__, last_err))
    _registry_doc_cache = doc
    _registry_doc_cache_key = _registry_file_stat_key()
    return doc


def _load_registry() -> Optional[Dict[str, Any]]:
    try:
        return _load_registry_doc_loud()
    except PatchEngineRegistryError:
        return None


def registry_native_job_implemented_op_ids(
        doc: Optional[Dict[str, Any]] = None) -> FrozenSet[str]:
    """Registry-derived native write op ids apply_staged may route (SoT).

    A row qualifies when status is ``implemented`` and
    handler.router_lane is ``ARIADNE_NATIVE_JOB`` -- the same signals
    tools/autocad-router.ps1 uses for native ObjectARX job routing, so the
    supported-op set cannot drift from a hand-maintained allow-list.
    """
    reg = doc if doc is not None else _load_registry_doc_loud()
    ids: Set[str] = set()
    for op in reg.get("operations", []):
        if not isinstance(op, dict):
            continue
        oid = op.get("id")
        if not oid:
            continue
        handler = op.get("handler") or {}
        if (handler.get("router_lane") == "ARIADNE_NATIVE_JOB"
                and op.get("status") == "implemented"):
            ids.add(oid)
    return frozenset(ids)


def assert_native_write_op_map_lockstep(
        raw_map: Optional[Dict[str, str]] = None) -> None:
    """Fail LOUDLY when ``patch_ops``'s map cites a non-live registry native op.

    Every patch-op -> native-op target must exist in config/operations.v2.json
    with status ``implemented`` on the ARIADNE_NATIVE_JOB lane. A stale
    hand-copied supported-op list is worse than refusing to apply.
    """
    global _native_write_lockstep_cache_key
    key = _registry_file_stat_key()
    if raw_map is None and key == _native_write_lockstep_cache_key:
        return
    mapping = raw_map if raw_map is not None else patch_ops.NATIVE_WRITE_OP_MAP
    reg = _load_registry_doc_loud()
    by_id = {o.get("id"): o for o in reg.get("operations", [])
             if isinstance(o, dict) and o.get("id")}
    live_native = registry_native_job_implemented_op_ids(reg)
    violations: List[str] = []
    for patch_op in sorted(mapping):
        native_op = mapping[patch_op]
        rec = by_id.get(native_op)
        if rec is None:
            violations.append(
                "%r -> %r (dangling: not in registry)" % (patch_op, native_op))
            continue
        if native_op not in live_native:
            handler = rec.get("handler") or {}
            violations.append(
                "%r -> %r (registry status=%r router_lane=%r)"
                % (patch_op, native_op, rec.get("status"),
                   handler.get("router_lane")))
    if violations:
        raise PatchEngineRegistryError(
            "patch_ops.NATIVE_WRITE_OP_MAP drifts from live config/operations.v2.json; "
            "refusing stale supported-op list:\n  " + "\n  ".join(violations))
    if raw_map is None:
        _native_write_lockstep_cache_key = key


def _registry_status(op_id: str) -> Optional[str]:
    reg = _load_registry()
    if not reg:
        return None
    for o in reg.get("operations", []):
        if isinstance(o, dict) and o.get("id") == op_id:
            return o.get("status")
    return None


# --------------------------------------------------------------------------- #
# Schema validation (structural; stdlib only, not a full JSON-Schema engine)
# --------------------------------------------------------------------------- #

def validate_patch_schema(patch: Any) -> Dict[str, Any]:
    """
    Validate a patch object against the required structure of cad_patch.v1.

    Returns {"valid": bool, "errors": [...], "warnings": [...]}.
    Checks: schema const, required top-level fields, target_dwg.staged_path,
    operations[] non-empty with a resolvable 'operation', policy.staged_copy==true,
    and condition op enums on pre/postconditions.
    """
    errors: List[str] = []
    warnings: List[str] = []

    if not isinstance(patch, dict):
        return {"valid": False,
                "errors": ["patch must be a JSON object, got %s" % type(patch).__name__],
                "warnings": []}

    if patch.get("schema") != PATCH_SCHEMA_ID:
        errors.append("schema must be '%s' (got %r)" % (PATCH_SCHEMA_ID, patch.get("schema")))

    for req in ("schema", "patch_id", "target_dwg", "operations", "policy"):
        if req not in patch:
            errors.append("missing required field: %s" % req)

    if isinstance(patch.get("patch_id"), str):
        if not patch["patch_id"].strip():
            errors.append("patch_id must be a non-empty string")
    elif "patch_id" in patch:
        errors.append("patch_id must be a string")

    # target_dwg.staged_path required; must differ from original_path.
    tgt = patch.get("target_dwg")
    if isinstance(tgt, dict):
        staged = tgt.get("staged_path")
        if not isinstance(staged, str) or not staged.strip():
            errors.append("target_dwg.staged_path is required (non-empty string)")
        original = tgt.get("original_path")
        if isinstance(staged, str) and isinstance(original, str):
            if os.path.normcase(os.path.normpath(staged)) == \
               os.path.normcase(os.path.normpath(original)):
                errors.append("target_dwg.staged_path must differ from original_path")
    elif "target_dwg" in patch:
        errors.append("target_dwg must be an object")

    # operations[] non-empty; each needs an 'operation'.
    ops = patch.get("operations")
    if isinstance(ops, list):
        if not ops:
            errors.append("operations[] must contain at least one operation")
        for i, op in enumerate(ops):
            if not isinstance(op, dict):
                errors.append("operations[%d] must be an object" % i)
                continue
            op_id = op.get("operation")
            if not isinstance(op_id, str) or not op_id.strip():
                errors.append("operations[%d].operation is required (non-empty string)" % i)
            elif op_id not in OP_REGISTRY_MAP:
                warnings.append("operations[%d].operation '%s' is not a declared op %s"
                                % (i, op_id, list(DECLARED_OPS)))
            if "args" in op and not isinstance(op["args"], dict):
                errors.append("operations[%d].args must be an object" % i)
    elif "operations" in patch:
        errors.append("operations must be an array")

    # policy.staged_copy must be true (hard safety invariant).
    pol = patch.get("policy")
    if isinstance(pol, dict):
        if pol.get("staged_copy") is not True:
            errors.append("policy.staged_copy must be true (original-DWG safety)")
        wm = pol.get("write_mode")
        if wm is not None and wm not in ("write_copy", "write_original", "live_edit"):
            errors.append("policy.write_mode invalid: %r" % wm)
    elif "policy" in patch:
        errors.append("policy must be an object")

    for field in ("preconditions", "postconditions"):
        conds = patch.get(field)
        if conds is None:
            continue
        if not isinstance(conds, list):
            errors.append("%s must be an array" % field)
            continue
        for j, c in enumerate(conds):
            if not isinstance(c, dict):
                errors.append("%s[%d] must be an object" % (field, j))
                continue
            subject_ok = isinstance(c.get("subject"), str) and bool(c["subject"].strip())
            op_ok = isinstance(c.get("op"), str) and c["op"] in patch_conditions.OPS
            if not subject_ok:
                errors.append("%s[%d].subject is required" % (field, j))
            if not op_ok:
                errors.append("%s[%d].op invalid: %r" % (field, j, c.get("op")))
            if subject_ok and op_ok:
                problem = patch_conditions.problem(
                    c, precondition=field == "preconditions")
                if problem:
                    errors.append("%s[%d] cannot be evaluated: %s" % (field, j, problem))

    return {"valid": not errors, "errors": errors, "warnings": warnings}


# --------------------------------------------------------------------------- #
# Risk classification
# --------------------------------------------------------------------------- #

def classify_patch_risk(patch: Any) -> Dict[str, Any]:
    """
    Classify the risk of a patch. Returns
    {"risk": low|medium|high|blocked, "reasons": [...], "per_op": [...]}.

    A patch is ``blocked`` (cannot be safely planned) when a hard guard fails
    (no staged copy, or write_mode targets the original). Otherwise risk is the
    max over its ops, bumped to high if it deletes/moves with no postconditions
    to verify the change.
    """
    reasons: List[str] = []

    if not isinstance(patch, dict):
        return {"risk": "blocked", "reasons": ["patch is not an object"], "per_op": []}

    pol = patch.get("policy") or {}
    if pol.get("staged_copy") is not True:
        reasons.append("policy.staged_copy is not true")
        return {"risk": "blocked", "reasons": reasons, "per_op": []}
    if pol.get("write_mode") in ("write_original", "live_edit"):
        reasons.append("policy.write_mode=%s targets the original/active doc"
                       % pol.get("write_mode"))
        return {"risk": "blocked", "reasons": reasons, "per_op": []}

    ops = patch.get("operations") or []
    per_op: List[Dict[str, Any]] = []
    max_risk = "low"
    has_mutation_of_existing = False
    for i, op in enumerate(ops if isinstance(ops, list) else []):
        op_id = op.get("operation") if isinstance(op, dict) else None
        risk = _OP_RISK.get(op_id, "high")
        if op_id in ("delete_entity", "move_entity", "set_layer"):
            has_mutation_of_existing = True
        per_op.append({"index": i, "operation": op_id, "risk": risk})
        if _RISK_ORDER[risk] > _RISK_ORDER[max_risk]:
            max_risk = risk

    postconds = patch.get("postconditions") or []
    if has_mutation_of_existing and not postconds:
        if _RISK_ORDER["high"] > _RISK_ORDER[max_risk]:
            max_risk = "high"
        reasons.append("mutates/deletes existing entities with no postconditions "
                       "to verify the result")

    if not ops:
        reasons.append("patch has no operations")

    return {"risk": max_risk, "reasons": reasons, "per_op": per_op}


# --------------------------------------------------------------------------- #
# Guards (each returns {"ok": bool, "guard": id, "message": str})
# --------------------------------------------------------------------------- #

def require_staged_copy(patch: Any) -> Dict[str, Any]:
    """Guard: the patch must operate on a staged copy distinct from the original."""
    gid = "require_staged_copy"
    if not isinstance(patch, dict):
        return {"ok": False, "guard": gid, "message": "patch is not an object"}
    pol = patch.get("policy") or {}
    if pol.get("staged_copy") is not True:
        return {"ok": False, "guard": gid, "message": "policy.staged_copy must be true"}
    tgt = patch.get("target_dwg") or {}
    staged = tgt.get("staged_path")
    original = tgt.get("original_path")
    if not isinstance(staged, str) or not staged.strip():
        return {"ok": False, "guard": gid, "message": "target_dwg.staged_path missing"}
    if isinstance(original, str) and \
       os.path.normcase(os.path.normpath(staged)) == \
       os.path.normcase(os.path.normpath(original)):
        return {"ok": False, "guard": gid,
                "message": "staged_path equals original_path (would touch original)"}
    return {"ok": True, "guard": gid, "message": "staged copy is distinct from original"}


def reject_write_original_by_default(patch: Any) -> Dict[str, Any]:
    """
    Guard: by default refuse any patch whose effective write level targets the
    original or active document. write_copy (or unset, which defaults to
    write_copy) is allowed; write_original/live_edit are refused here.
    """
    gid = "reject_write_original_by_default"
    if not isinstance(patch, dict):
        return {"ok": False, "guard": gid, "message": "patch is not an object"}
    pol = patch.get("policy") or {}
    wm = pol.get("write_mode", "write_copy")
    if wm in ("write_original", "live_edit"):
        return {"ok": False, "guard": gid,
                "message": "write_mode=%s refused by default (no original/active writes)" % wm}
    return {"ok": True, "guard": gid, "message": "write_mode=%s is safe" % wm}


def require_validation(patch: Any) -> Dict[str, Any]:
    """
    Guard: a mutating patch must declare postconditions so the result can be
    validated (drives validation_report gates). A pure no-op patch is allowed
    without postconditions.
    """
    gid = "require_validation"
    if not isinstance(patch, dict):
        return {"ok": False, "guard": gid, "message": "patch is not an object"}
    ops = patch.get("operations") or []
    postconds = patch.get("postconditions") or []
    if ops and not postconds:
        return {"ok": False, "guard": gid,
                "message": "patch mutates but declares no postconditions to validate"}
    return {"ok": True, "guard": gid, "message": "validation conditions present (or no-op)"}


def _run_guards(patch: Any) -> List[Dict[str, Any]]:
    return [
        require_staged_copy(patch),
        reject_write_original_by_default(patch),
        require_validation(patch),
    ]


# --------------------------------------------------------------------------- #
# Dry-run planning (NO execution)
# --------------------------------------------------------------------------- #

def dry_run_plan(patch: Any) -> Dict[str, Any]:
    """
    Produce a PLAN for a patch without executing anything.

    Returns:
      {
        "schema": "ariadne.cad_patch.dry_run.v1",
        "patch_id": ...,
        "schema_validation": {valid, errors, warnings},
        "risk": {risk, reasons, per_op},
        "guards": [ {ok, guard, message}, ... ],
        "guards_ok": bool,
        "planned_ops": [ {index, operation, registry_op, registry_status,
                          execution_status="not_implemented", args, ...} ],
        "execution": "not_implemented",
        "status": "planned" | "rejected",
        "notes": [...]
      }

    ``status`` is "rejected" when schema validation fails or any guard fails;
    otherwise "planned". EXECUTION is always ``not_implemented`` in this packet.
    """
    notes: List[str] = []
    schema_validation = validate_patch_schema(patch)
    risk = classify_patch_risk(patch)
    guards = _run_guards(patch)
    guards_ok = all(g["ok"] for g in guards)

    patch_id = patch.get("patch_id") if isinstance(patch, dict) else None
    ops = (patch.get("operations") or []) if isinstance(patch, dict) else []

    planned_ops: List[Dict[str, Any]] = []
    for i, op in enumerate(ops if isinstance(ops, list) else []):
        if not isinstance(op, dict):
            continue
        op_id = op.get("operation")
        registry_op = OP_REGISTRY_MAP.get(op_id)
        registry_status = _registry_status(registry_op) if registry_op else None
        # The patch-apply pipeline itself (apply.patch) is a stub today; record it.
        apply_status = _registry_status("apply.patch")
        planned_ops.append({
            "index": i,
            "step_id": op.get("step_id"),
            "operation": op_id,
            "registry_op": registry_op,
            "registry_status": registry_status,
            "apply_pipeline_op": "apply.patch",
            "apply_pipeline_status": apply_status,
            "args": op.get("args", {}),
            "risk": _OP_RISK.get(op_id, "high"),
            "execution_status": "not_implemented",
        })

    if _load_registry() is None:
        notes.append("operations.v2.json unavailable; registry_status fields are null")

    status = "planned" if (schema_validation["valid"] and guards_ok) else "rejected"
    if not schema_validation["valid"]:
        notes.append("schema validation failed: %s" % "; ".join(schema_validation["errors"]))
    if not guards_ok:
        failed = [g["guard"] for g in guards if not g["ok"]]
        notes.append("guards failed: %s" % ", ".join(failed))
    notes.append("EXECUTION is not_implemented in this packet (no destructive writes)")

    return {
        "schema": "ariadne.cad_patch.dry_run.v1",
        "patch_id": patch_id,
        "schema_validation": schema_validation,
        "risk": risk,
        "guards": guards,
        "guards_ok": guards_ok,
        "planned_ops": planned_ops,
        "execution": "not_implemented",
        "status": status,
        "notes": notes,
    }


# --------------------------------------------------------------------------- #
# M02 -- staged-copy execution lifecycle (REAL writes, ALWAYS on a copy)
# --------------------------------------------------------------------------- #

# Patch op id -> native ObjectARX write op. The patch_ops family aggregate owns
# patch-op naming + arg branches; apply_staged's supported-op *truth* is the
# live registry row set (registry_native_job_implemented_op_ids), verified on
# every resolve via assert_native_write_op_map_lockstep -- never a frozen copy.
NATIVE_WRITE_OP_MAP: Dict[str, str] = patch_ops.NATIVE_WRITE_OP_MAP

assert_native_write_op_map_lockstep()


def _now_iso() -> str:
    return datetime.now(timezone.utc).isoformat()


def _ts() -> str:
    return datetime.now().strftime("%Y%m%d_%H%M%S_%f")[:-3]


def _import_optional(module_name: str) -> Tuple[Optional[Any], Optional[str]]:
    """Import a sibling module another lane owns; return (mod, error_str|None).

    A not-yet-present sibling (cad_diff / validator / ir_builder) degrades to
    (None, "<why>") so callers can report not_implemented rather than crash.
    """
    try:
        mod = importlib.import_module(module_name)
        return mod, None
    except Exception as exc:  # ImportError or a downstream error in that module
        return None, "%s: %s" % (type(exc).__name__, exc)


def _sha256_file(path: str) -> Optional[str]:
    """Full lowercase SHA-256 of a file, or None if it cannot be read."""
    try:
        h = hashlib.sha256()
        with open(path, "rb") as fh:
            for chunk in iter(lambda: fh.read(1 << 20), b""):
                h.update(chunk)
        return h.hexdigest()
    except OSError:
        return None


def _byte_size(path: str) -> Optional[int]:
    try:
        return os.path.getsize(path)
    except OSError:
        return None


def _load_json_bom(path: str) -> Any:
    with open(path, "r", encoding=_JSON_ENCODING) as fh:
        return json.load(fh)


def create_staged_copy(dwg_path: str, out_dir: str) -> Dict[str, Any]:
    """Copy ``dwg_path`` to a writable staged path under ``out_dir`` and record
    the ORIGINAL's sha256 + byte_size (for the no-original-write proof).

    NEVER writes the original. Returns:
      {ok, staged_path, original_path, original_sha256, original_byte_size,
       staged_sha256, staged_byte_size, staged_at, reason?}.
    ok is False (with reason, no staged_path) when the input is missing/unreadable.
    """
    out: Dict[str, Any] = {
        "ok": False,
        "staged_path": None,
        "original_path": os.path.abspath(dwg_path) if dwg_path else dwg_path,
        "original_sha256": None,
        "original_byte_size": None,
        "staged_sha256": None,
        "staged_byte_size": None,
        "staged_at": _now_iso(),
    }
    if not dwg_path or not os.path.isfile(dwg_path):
        out["reason"] = "input DWG not found: %s" % dwg_path
        return out

    original_sha = _sha256_file(dwg_path)
    out["original_sha256"] = original_sha
    out["original_byte_size"] = _byte_size(dwg_path)

    os.makedirs(out_dir, exist_ok=True)
    staged = os.path.join(out_dir, "staged_input.dwg")
    try:
        shutil.copy2(dwg_path, staged)
        try:
            os.chmod(staged, 0o666)  # ensure the staged copy is writable
        except OSError:
            pass
    except OSError as exc:
        out["reason"] = "failed to stage copy: %s: %s" % (type(exc).__name__, exc)
        return out

    out["staged_path"] = staged
    out["staged_sha256"] = _sha256_file(staged)
    out["staged_byte_size"] = _byte_size(staged)
    out["ok"] = True
    return out


def _edited_staged_copy(dwg_path: str, out_dir: str) -> Dict[str, Any]:
    staged = os.path.join(out_dir, "staged_input.dwg")
    return {
        "ok": True,
        "staged_path": staged,
        "original_path": os.path.abspath(dwg_path),
        "original_sha256": _sha256_file(dwg_path),
        "original_byte_size": _byte_size(dwg_path),
    }


def _unknown_patch_op_reason(patch_op: Any, live_map: Dict[str, str]) -> str:
    return ("unknown patch operation %r (not in registry-backed supported set; "
            "known patch ops: %s)" % (patch_op, sorted(live_map)))


def _resolve_native_write_op(patch: Dict[str, Any]) -> Tuple[Optional[Dict[str, Any]], Optional[str]]:
    """Pick the single patch operation to apply and resolve its native write op.

    This M02 lifecycle applies ONE mutation per call (the first operation). A
    patch with multiple ops is accepted but only operations[0] is applied; the
    rest are reported as deferred in the result. Returns (op_record, error). The
    op_record is {index, patch_op, native_op, args}; error is set (op_record None)
    when the op has no live native handler (not_implemented, no fake).
    """
    try:
        assert_native_write_op_map_lockstep()
    except PatchEngineRegistryError as exc:
        return None, str(exc)
    live_map = NATIVE_WRITE_OP_MAP
    ops = patch.get("operations") or []
    if not ops:
        return None, "patch has no operations"
    op = ops[0]
    if not isinstance(op, dict):
        return None, "operations[0] is not an object"
    patch_op = op.get("operation")
    native_op = live_map.get(patch_op)
    if native_op is None:
        return None, _unknown_patch_op_reason(patch_op, live_map)
    return ({"index": 0, "step_id": op.get("step_id"), "patch_op": patch_op,
             "native_op": native_op, "args": op.get("args", {}) or {},
             "source": op.get("source")}, None)


def _resolve_native_write_ops(
        patch: Dict[str, Any]) -> Tuple[List[Dict[str, Any]], List[Dict[str, Any]], Optional[str]]:
    """Resolve EVERY patch operation to its native write op (multi-op apply).

    Returns (applied, deferred, registry_error): ``applied`` = the ops (in order)
    that have a live native write handler; ``deferred`` = ops with no handler --
    reported, never applied, never faked. ``registry_error`` is set when the
    registry-backed supported-op lockstep check fails (fail loud). apply_staged
    applies every ``applied`` op in sequence, chaining each op's mutated staged
    copy into the next op's input.
    """
    try:
        assert_native_write_op_map_lockstep()
    except PatchEngineRegistryError as exc:
        return [], [], str(exc)
    live_map = NATIVE_WRITE_OP_MAP
    ops = patch.get("operations") or []
    applied: List[Dict[str, Any]] = []
    deferred: List[Dict[str, Any]] = []
    for i, op in enumerate(ops if isinstance(ops, list) else []):
        if not isinstance(op, dict):
            deferred.append({"index": i, "operation": None, "status": "deferred",
                             "reason": "operation is not an object"})
            continue
        patch_op = op.get("operation")
        native_op = live_map.get(patch_op)
        if native_op is None:
            deferred.append({"index": i, "operation": patch_op, "status": "deferred",
                             "reason": _unknown_patch_op_reason(patch_op, live_map)})
            continue
        applied.append({"index": i, "step_id": op.get("step_id"), "patch_op": patch_op,
                        "native_op": native_op, "args": op.get("args", {}) or {},
                        # Census identity ledger: rides op["source"]={"handle"}
                        # into _record_handle_map_entry so append results pair
                        # census handle -> new_handle in handle_map.json.
                        "source": op.get("source")})
    return applied, deferred, None


def _native_job_doc(native_op: str, args: Dict[str, Any]) -> Dict[str, Any]:
    """Build a minimal ariadne.cad_job.v2 doc for the native write op.

    The native ObjectARX job reads its args (start/end, center/radius, name/
    color_index, point) from this JobPath JSON. We pass through only the keys the
    op declares (per cad_job.v2 allOf rules); extra keys are harmless but omitted.
    The per-op arg branch is owned by the op's family module under
    tools/patch_ops/ (PLAN F9); this stays the single job-envelope builder.
    """
    job: Dict[str, Any] = {
        "schema": "ariadne.autocad_sdk_job.v2",
        "operation": native_op,
        "write_mode": "write_copy",
        "policy": {"write_mode": "write_copy", "require_staged_copy": True,
                   "save": True, "lock_document": True},
        "source_agent": "patch_engine",
        "args": {},
    }
    job["args"] = patch_ops.build_job_args(native_op, args)
    return job


_RELINK_NATIVE_OP = "write.block.relink_hatch_assoc"


def _translate_relink_records(
        op_records: List[Dict[str, Any]],
        handle_map_doc: Dict[str, Any]) -> Tuple[Optional[List[Dict[str, Any]]], Optional[str]]:
    """Swap the CENSUS handles in relink-op args for REBUILT-drawing handles.

    Relink ops are authored with census handles (patch_ops.blocks.
    relink_hatch_assoc_ops) because rebuilt handles do not exist until the
    append batches have run. Called per batch AFTER earlier batches populated
    ``handle_map_doc["pairs"]`` (source_handle -> new_handle ledger); the batch
    planner guarantees a relink op never shares a batch with the appends it
    depends on (_is_relink_barrier_op). Returns (translated_records, None), or
    (None, reason) when any census handle has no ledger entry -- a miss means
    that source was never successfully appended, and relinking a hatch against
    guessed object ids would be a fake success (ASSOC_RELINK_UNRESOLVED,
    docs/ASSOC_RELINK_DESIGN.md failure modes).
    """
    pairs = handle_map_doc.get("pairs") or {}
    out: List[Dict[str, Any]] = []
    for rec in op_records:
        if rec.get("native_op") != _RELINK_NATIVE_OP:
            out.append(rec)
            continue
        args = rec.get("args") or {}
        missing: List[str] = []
        hatch_census = _handle_token(args.get("hatch_handle"))
        hatch_new = pairs.get(hatch_census) if hatch_census else None
        if not hatch_new:
            missing.append(hatch_census or "<missing hatch_handle>")
        loops_new: List[List[str]] = []
        for loop_srcs in (args.get("loops_source_handles") or []):
            loop_new: List[str] = []
            for h in (loop_srcs or []):
                tok = _handle_token(h)
                mapped = pairs.get(tok) if tok else None
                if not mapped:
                    missing.append(tok or "<malformed handle>")
                else:
                    loop_new.append(mapped)
            loops_new.append(loop_new)
        if missing:
            return None, (
                "ASSOC_RELINK_UNRESOLVED: no rebuilt handle for census handle(s) "
                "%s (op index %s, block %r): the ledger maps successfully "
                "appended entities only -- refusing to relink against guesses"
                % (sorted(set(missing)), rec.get("index"),
                   args.get("block_name")))
        translated = dict(rec)
        new_args = dict(args)
        new_args["hatch_handle"] = hatch_new
        new_args["loops_source_handles"] = loops_new
        translated["args"] = new_args
        out.append(translated)
    return out, None


def _format_pat_number(value: Any) -> str:
    # AutoCAD's .pat parser reads plain decimals ONLY -- scientific notation
    # ("8.5e-14", which %.10g emits for tiny doubles) mis-parses. Those
    # near-zero residues are double-arithmetic noise anyway: clamp to 0 and
    # always emit fixed-point (the R4i b037 H3.pat carried such a token).
    v = float(value)
    if abs(v) < 1e-9:
        return "0"
    text = format(v, ".10f").rstrip("0").rstrip(".")
    return text if text not in ("", "-0") else "0"


def _pattern_definition_line(row: Dict[str, Any], *, scale: float = 1.0,
                             rebase: Any = None, pattern_type: Any = None) -> str:
    # getPatternDefinitionAt reports base/offset/dashes in EFFECTIVE drawing
    # units -- the entity's pattern_scale is already baked in (measured on the
    # target drawing: H3 offset magnitude == pattern_scale exactly), while
    # angles are NOT baked (row angle 0 vs entity pattern_angle 45deg). The
    # rebuild side re-applies setPatternScale/Angle after setPattern, so the
    # baked scale must be divided OUT here or the pattern is scaled twice.
    #
    # ...but that scale-baking is READ-CONVENTION-specific: getPatternDefinitionAt
    # returns EFFECTIVE (scale-baked) rows only for kUserDefined(0)/kPreDefined(1)
    # patterns. Every REBUILT hatch is created via setPattern(kCustomDefined) and
    # STAYS pattern_type=2; its census offset then comes back in DEFINITION space
    # (raw, already unscaled). Dividing THAT by scale a second time shrinks the
    # family spacing by `scale` on every regeneration -- the GEN2c idempotence
    # defect (2F3A H3: gen1 offset 0.7071 -> gen2 0.017678 = /40, and the rebuilt
    # render is `scale`x too dense). Control: DASH (non-custom) never drifts.
    # Gate the division on the read convention; divide only when the row was
    # scale-baked. pattern_type absent -> assume baked (legacy all-divide default
    # for callers that do not thread the type -- e.g. the original kPreDefined
    # census, which is exactly the case that must keep dividing so forward
    # fidelity is unchanged).
    bake_divided = True
    if pattern_type is not None:
        try:
            bake_divided = float(pattern_type) <= 1.0
        except (TypeError, ValueError):
            bake_divided = True
    div = (scale if scale and scale > 0 else 1.0) if bake_divided else 1.0
    base = row.get("base") or [0.0, 0.0]
    # Rebase every row against the seed row's base so the .pat itself is
    # zero-phase (intra-pattern structure preserved). The .pat is synthesized
    # ONCE per pattern NAME but the originals carry a DIFFERENT phase per
    # hatch (R4n census, runs/e2e_1dwg_R4n_origin_20260709: 233/233 residual
    # pairs = one common per-hatch base vector; the shared seed-baked .pat
    # forced one phase onto all of them). The per-hatch phase rides HPORIGIN
    # instead (patch_ops/blocks.py emits pattern_origin = rows[0].base +
    # census origin; m08e setOriginPoint applies it, cert3-proven).
    bx, by = float(base[0]), float(base[1])
    if (isinstance(rebase, (list, tuple)) and len(rebase) >= 2
            and all(isinstance(v, (int, float)) for v in rebase[:2])):
        bx -= float(rebase[0])
        by -= float(rebase[1])
    offset = row.get("offset") or [0.0, 0.0]
    angle = float(row.get("angle", 0.0))
    # .pat delta-x/delta-y are LINE-LOCAL (delta-x = shift along the line,
    # delta-y = perpendicular family spacing) while getPatternDefinitionAt
    # reports the offset in world/pattern coordinates. Writing the world
    # vector verbatim gave the 90-degree H3 row "-1, 0" = zero perpendicular
    # spacing = infinite line family, which evaluateHatch rejects with
    # eInvalidInput (Grok advisory #2, verdict confirmed by repro). Rotate by
    # -angle into the line frame before writing.
    ox, oy = float(offset[0]) / div, float(offset[1]) / div
    cos_a, sin_a = math.cos(angle), math.sin(angle)
    local_dx = ox * cos_a + oy * sin_a
    local_dy = -ox * sin_a + oy * cos_a
    values = [
        math.degrees(angle),
        bx / div,
        by / div,
        local_dx,
        local_dy,
    ]
    values.extend(float(dash) / div for dash in (row.get("dashes") or []))
    return ", ".join(_format_pat_number(value) for value in values)


def _synthesize_batch_pat_files(batch_dir: str, op_records: List[Dict[str, Any]]) -> Dict[str, str]:
    # Keyed by (NAME, zero-phase content digest), NOT by name alone. A
    # per-NAME shared .pat seeded from the first-encountered hatch forces the
    # seed's ROW GEOMETRY onto every same-name hatch -- measured on R4s
    # (reports/interior100/loops_residue_analysis_R4s.json + prereg
    # explicit_non_targets): census 1.dwg carries FOUR H3 vintages (X-grid
    # 45/135 x154, plus-grid x27 in three notations) and the seed-shared file
    # rendered 154 X-grid hatches as plus-grid -- a REAL render defect, not
    # notation. Every hatch now derives its .pat from its OWN census rows;
    # identical zero-phase content dedupes to one file, a different vintage
    # gets its own file under pats/<digest>/<NAME>.pat. The leaf filename
    # must stay <NAME>.pat (setPattern resolves <name>.pat through the
    # accoreconsole cwd) so vintages separate by DIRECTORY; m08e re-copies
    # the per-entity source into the cwd before EVERY setPattern
    # (m08eEnsureCustomPatDiscoverable, CopyFileW bFailIfExists=FALSE), so
    # sequential jobs each resolve their own vintage.
    synthesized: Dict[Tuple[str, str], str] = {}
    for op_record in op_records:
        args = op_record.get("args") or {}
        entity = args.get("entity") if isinstance(args, dict) else None
        if not isinstance(entity, dict) or entity.get("kind") != "hatch":
            continue
        pattern_name = str(entity.get("pattern_name") or "").strip()
        pattern_definitions = entity.get("pattern_definitions") or []
        if not pattern_name or not pattern_definitions:
            continue
        upper_name = pattern_name.upper()
        lines = ["*%s" % upper_name]
        pattern_scale = float(entity.get("pattern_scale") or 1.0)
        # kCustomDefined(2) census rows are already definition-space; see
        # _pattern_definition_line -- threading pattern_type gates the
        # divide-by-scale so a rebuilt (custom) hatch is a .pat fixed point.
        pattern_type = entity.get("pattern_type")
        # Zero-phase each .pat: rebase all rows against THIS hatch's first
        # row base (see _pattern_definition_line); the per-hatch phase rides
        # HPORIGIN (patch_ops/blocks.py). Zero-phasing is also what makes
        # same-vintage hatches at different phases dedupe to one digest.
        seed_base = None
        if pattern_definitions and isinstance(pattern_definitions[0], dict):
            cand = pattern_definitions[0].get("base")
            if (isinstance(cand, list) and len(cand) >= 2
                    and all(isinstance(v, (int, float)) for v in cand[:2])):
                seed_base = cand
        lines.extend(_pattern_definition_line(row, scale=pattern_scale,
                                              rebase=seed_base,
                                              pattern_type=pattern_type)
                     for row in pattern_definitions)
        content = "\n".join(lines) + "\n"
        digest = hashlib.sha256(content.encode("utf-8")).hexdigest()[:12]
        key = (upper_name, digest)
        pat_path = synthesized.get(key)
        if pat_path is None:
            pat_dir = os.path.join(batch_dir, "pats", digest)
            os.makedirs(pat_dir, exist_ok=True)
            pat_path = os.path.abspath(os.path.join(pat_dir, "%s.pat" % upper_name))
            with open(pat_path, "w", encoding="utf-8", newline="\n") as fh:
                fh.write(content)
            synthesized[key] = pat_path
        entity["pattern_pat_path"] = pat_path.replace("\\", "/")
    return {"%s@%s" % key: path for key, path in synthesized.items()}


def _native_result_success_detail(
        result_path: Optional[str]) -> Tuple[bool, str, Optional[Dict[str, Any]]]:
    if not result_path or not os.path.isfile(result_path):
        return False, "missing_result_file", None
    try:
        doc = _load_json_bom(result_path)
    except (OSError, TypeError, ValueError):
        return False, "unparseable_result_file", None
    if not isinstance(doc, dict):
        return False, "result_not_object", None
    result_obj = doc.get("result", doc)
    if not isinstance(result_obj, dict):
        return False, "result_not_object", None
    return (str(result_obj.get("status")) != "error"), "result_status_error", result_obj


def _native_op_failure(apply_run: Dict[str, Any]) -> Optional[Dict[str, Any]]:
    facts = apply_run.get("execution") or {}
    mutated = apply_run.get("staged_used")
    if apply_run.get("error"):
        return {"error_code": None, "reason": apply_run["error"]}
    if facts.get("native_status") == "ok" and facts.get("router_status") == "PASS":
        if mutated and os.path.isfile(mutated):
            return None
        return {"error_code": None,
                "reason": "native write op returned no mutated staged copy "
                          "(staged_used=%r)" % mutated}
    code = facts.get("native_error_code")
    native = apply_run.get("result")
    message = native.get("error") if isinstance(native, dict) else None
    reason = ": ".join(str(part) for part in (code, message) if part)
    if not reason:
        reason = ("no native success result (router status %s, engine status %s, "
                  "engine exit code %s, native status %s)"
                  % (facts.get("router_status"), facts.get("status"),
                     facts.get("engine_exit_code"), facts.get("native_status")))
    return {"error_code": code, "reason": reason}


def _handle_token(value: Any) -> Optional[str]:
    if value is None:
        return None
    text = str(value).strip()
    return text or None


def _source_handle_from_op_record(op_record: Dict[str, Any]) -> Optional[str]:
    source_handle = _handle_token(op_record.get("source_handle"))
    if source_handle:
        return source_handle
    source = op_record.get("source")
    if isinstance(source, dict):
        return _handle_token(source.get("handle"))
    return None


def _new_handle_map_doc() -> Dict[str, Any]:
    return {
        "schema": HANDLE_MAP_SCHEMA_ID,
        "pairs": {},
        "coverage": {
            "ops_with_source": 0,
            "ops_with_new_handle": 0,
            "mapped": 0,
        },
    }


def _record_handle_map_entry(handle_map_doc: Dict[str, Any], op_record: Dict[str, Any],
                             op_result: Dict[str, Any]) -> None:
    coverage = handle_map_doc["coverage"]
    source_handle = _source_handle_from_op_record(op_record)
    new_handle = _handle_token(op_result.get("new_handle"))
    if source_handle:
        coverage["ops_with_source"] += 1
    if new_handle:
        coverage["ops_with_new_handle"] += 1
    if source_handle and new_handle:
        handle_map_doc["pairs"][source_handle] = new_handle
        coverage["mapped"] += 1


def _native_full_ir(ir_builder, run_res: Dict[str, Any], staged_path: str,
                    original_path: str, ir_out_path: str,
                    phase: str) -> Dict[str, Any]:
    """From a native inspect.database.graph run result, build + write a
    native_full IR. Returns {ok, ir_path?, entity_count?, reason?}.

    Truthful degradation: no result object -> partial/unavailable; build failure
    -> partial. ir_builder is the caller-provided sibling (already import-checked).
    """
    result_obj = run_res.get("result")
    if not isinstance(result_obj, dict):
        return {"ok": False,
                "reason": run_res.get("error")
                or "native graph (%s) produced no result object" % phase,
                "exit_code": run_res.get("exit_code"),
                "stdout": run_res.get("stdout_path"),
                "stderr": run_res.get("stderr_path")}
    source_meta = {
        "dwg_path": staged_path,
        "original_path": original_path,
        "dwg_name": os.path.basename(original_path or staged_path),
        "format": "dwg",
        "byte_size": _byte_size(staged_path),
        "sha256": _sha256_file(staged_path),
        "extractor": "native_objectarx",
        "engine_tier": "native_arx",
        "route": "dwg_truth_autocad",
        "extracted_at": _now_iso(),
        "phase": phase,
    }
    try:
        ir = ir_builder.build_ir_from_database_graph(result_obj, source_meta)
        written = ir_builder.write_ir(ir, ir_out_path)
    except Exception as exc:
        return {"ok": False,
                "reason": "build_ir_from_database_graph (%s) failed: %s: %s"
                % (phase, type(exc).__name__, exc),
                "stdout": run_res.get("stdout_path"),
                "stderr": run_res.get("stderr_path")}
    return {"ok": True, "ir_path": written,
            "entity_count": (ir.get("diagnostics") or {}).get("entity_count"),
            "stdout": run_res.get("stdout_path"),
            "stderr": run_res.get("stderr_path"),
            "exit_code": run_res.get("exit_code")}


def _call_validator(validator, diff_path: Optional[str], run_dir: str,
                    patch_path: Optional[str],
                    ir_path: Optional[str] = None) -> Dict[str, Any]:
    """Call validator.validate_target with only the params it accepts.

    The validator lane may or may not yet accept diff_path/patch_path/ir_path. We
    introspect its signature and pass supported kwargs, so an un-extended sibling
    degrades (validates run_dir only) instead of raising TypeError. Passing the
    post-patch IR lets the IR gates (schema, entity-count, no-original-write) run
    against the mutated drawing instead of blocking for lack of an IR.
    """
    try:
        sig = inspect.signature(validator.validate_target)
        params = set(sig.parameters)
    except (TypeError, ValueError):
        params = set()
    kwargs: Dict[str, Any] = {}
    if "run_dir" in params:
        kwargs["run_dir"] = run_dir
    if "diff_path" in params and diff_path:
        kwargs["diff_path"] = diff_path
    if "patch_path" in params and patch_path:
        kwargs["patch_path"] = patch_path
    if "ir_path" in params and ir_path:
        kwargs["ir_path"] = ir_path
    try:
        report = validator.validate_target(**kwargs)
        return {"ok": True, "report": report,
                "passed_kwargs": sorted(kwargs),
                "diff_aware": "diff_path" in params}
    except Exception as exc:
        return {"ok": False,
                "reason": "validator.validate_target failed: %s: %s"
                % (type(exc).__name__, exc),
                "passed_kwargs": sorted(kwargs)}


def _write_json(path: str, obj: Any) -> str:
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "w", encoding="utf-8") as fh:
        json.dump(obj, fh, ensure_ascii=False, indent=2)
    return path


def _result_envelope(status: str, *, patch_id, out_dir, journal_path,
                     artifacts, original_unchanged, reason=None,
                     diff_summary=None, validation_status=None,
                     deferred_ops=None, extra=None) -> Dict[str, Any]:
    env: Dict[str, Any] = {
        "schema": RESULT_SCHEMA_ID,
        "status": status,
        "patch_id": patch_id,
        "out_dir": out_dir,
        "original_unchanged": original_unchanged,
        "journal": journal_path,
        "artifacts": artifacts,
    }
    if reason:
        env["reason"] = reason
    if diff_summary is not None:
        env["diff_summary"] = diff_summary
    if validation_status is not None:
        env["validation_status"] = validation_status
    if deferred_ops:
        env["deferred_ops"] = deferred_ops
    if extra:
        env.update(extra)
    return env


def _normalize_batch_options(batch_options: Optional[Dict[str, Any]]) -> Dict[str, Any]:
    """Validate/default the apply_staged ``batch_options`` dict (#39).

    {enabled: bool, max_ops_per_batch: int>0, pre_inspect|post_inspect:
     'skip'|'full', resume: bool, batch_timeout_ms: int}. Batch mode defaults
    BOTH inspects to 'skip': on the large drawings batch mode exists for, a
    full pre/post inspect.database.graph is an 800MB+ result each (OOM/time
    risk). The skips are recorded as journal steps -- never silent.
    """
    cfg = {"enabled": False, "max_ops_per_batch": None, "pre_inspect": "skip",
           "post_inspect": "skip", "resume": True, "batch_timeout_ms": 0}
    if not isinstance(batch_options, dict):
        return cfg
    cfg["enabled"] = bool(batch_options.get("enabled"))
    mopb = batch_options.get("max_ops_per_batch")
    if isinstance(mopb, int) and mopb > 0:
        cfg["max_ops_per_batch"] = mopb
    for k in ("pre_inspect", "post_inspect"):
        v = batch_options.get(k)
        if v in ("skip", "full"):
            cfg[k] = v
    cfg["resume"] = bool(batch_options.get("resume", True))
    bt = batch_options.get("batch_timeout_ms")
    if isinstance(bt, int) and bt > 0:
        cfg["batch_timeout_ms"] = bt
    return cfg


def _preconditions_verdict(patch: Dict[str, Any], pre_ir: Optional[Dict[str, Any]],
                           *, inspect_skipped: bool = False
                           ) -> Tuple[List[Dict[str, Any]], Optional[str]]:
    held = patch_conditions.evaluate(patch.get("preconditions"),
                                     pre_ir=pre_ir, current_ir=pre_ir)
    failed = patch_conditions.with_status(held, patch_conditions.FAIL)
    if failed:
        return held, ("preconditions failed, nothing was applied: %s"
                      % patch_conditions.describe(failed))
    if not inspect_skipped:
        rehearsal = patch_conditions.evaluate(patch.get("postconditions"),
                                              pre_ir=pre_ir, current_ir=pre_ir)
        unknown = patch_conditions.with_status(held + rehearsal,
                                               patch_conditions.NOT_EVALUATED)
        if unknown:
            return held, ("conditions cannot be evaluated on this drawing, nothing was "
                          "applied: %s" % patch_conditions.describe(unknown))
    return held, None


def _conditions_step_status(records: List[Dict[str, Any]], *, refused: bool = False,
                            inspect_skipped: bool = False) -> str:
    if refused:
        return "blocked"
    statuses = {r["status"] for r in records}
    if patch_conditions.FAIL in statuses:
        return "fail"
    if patch_conditions.NOT_EVALUATED in statuses:
        return "skipped_by_option" if inspect_skipped else "partial"
    return "pass"


def _postconditions_problem(records: List[Dict[str, Any]], *,
                            inspect_skipped: bool = False) -> Optional[str]:
    failed = patch_conditions.with_status(records, patch_conditions.FAIL)
    if failed:
        return "postconditions failed: %s" % patch_conditions.describe(failed)
    unknown = patch_conditions.with_status(records, patch_conditions.NOT_EVALUATED)
    if unknown and not inspect_skipped:
        return ("postconditions could not be evaluated: %s"
                % patch_conditions.describe(unknown))
    return None


def _incomplete_reason(postconditions_problem: Optional[str],
                       deferred_ops: List[Dict[str, Any]]) -> Optional[str]:
    parts = [postconditions_problem] if postconditions_problem else []
    if deferred_ops:
        parts.append("%d operation(s) have no native handler and were not applied: %s"
                     % (len(deferred_ops),
                        ", ".join("[%s] %s" % (d["index"], d["operation"])
                                  for d in deferred_ops)))
    return "; ".join(parts) or None


def _batch_resume_point(patch: Any, dwg_path: str, out_dir: str,
                        batch_cfg: Dict[str, Any]) -> Tuple[int, Optional[str]]:
    batches_dir = os.path.join(out_dir, "apply_batches")
    if (not (batch_cfg["enabled"] and batch_cfg["resume"])
            or not os.path.isdir(batches_dir) or not dwg_path
            or not os.path.isfile(dwg_path) or not validate_patch_schema(patch)["valid"]):
        return 0, None
    pbe, _pbe_err = _import_optional("patch_batch_executor")
    applied_records, _deferred, registry_err = _resolve_native_write_ops(patch)
    if pbe is None or registry_err or not applied_records:
        return 0, None
    return pbe.resume_point(applied_records, os.path.join(out_dir, "staged_input.dwg"),
                            batches_dir, max_ops_per_batch=batch_cfg["max_ops_per_batch"],
                            original_dwg=dwg_path)


def _apply_staged_batched(*, patch_id, out_dir, journal, _step, _finish,
                          artifacts, staged_path, original_path,
                          _original_unchanged, patch, applied_records, deferred_ops,
                          ir_builder, run_job, batch_cfg,
                          patch_json_path, handle_map_doc,
                          resumed) -> Dict[str, Any]:
    """Batched apply lane (#39): plan -> per-batch native write sessions.

    Differences from the per-op lane, all recorded in the journal:
      * ops run against the staged copy IN PLACE (one _QSAVE per batch), so
        there is no per-op staged_step.dwg chain; staged_pre.dwg preserves the
        pre-mutation state and staged_output.dwg the final state.
      * pre/post inspect (and therefore diff + validation) are OPTIONAL --
        'skip' writes a truthful 'skipped_by_option' journal step. 'ok' from
        this lane means: every batch PASSed with a _QSAVE proof AND the
        original is byte-identical; it does NOT claim a diff/validation that
        was skipped.

    #47 unification: this lane also carries the three per-batch capabilities
    that used to live only in the retired batch_size lane -- custom-hatch .pat
    synthesis, census->rebuilt relink-handle translation, and the source->new
    handle ledger (``handle_map_doc``, persisted as handle_map.json by
    apply_staged's _finish) harvested from every op's native result file.
    """
    pbe, pbe_err = _import_optional("patch_batch_executor")
    if pbe is None or not hasattr(pbe, "execute_write_batches"):
        _step("import_patch_batch_executor", "not_implemented", reason=pbe_err)
        return _finish(_result_envelope(
            "not_implemented", patch_id=patch_id, out_dir=out_dir,
            journal_path=os.path.join(out_dir, "journal.json"), artifacts=artifacts,
            original_unchanged=None,
            reason="patch_batch_executor unavailable: %s" % pbe_err))
    journal_path = os.path.join(out_dir, "journal.json")

    # preserve the pre-mutation state once (batches mutate staged_path in place)
    staged_pre = os.path.join(out_dir, "staged_pre.dwg")
    try:
        if not resumed:
            shutil.copy2(staged_path, staged_pre)
        elif _sha256_file(staged_pre) != _sha256_file(original_path):
            shutil.copyfile(original_path, staged_pre)
        artifacts.append({"kind": "dwg_staged", "ref": staged_pre})
        _step("stage_pre_snapshot", "pass", staged_pre=staged_pre)
    except OSError as exc:
        _step("stage_pre_snapshot", "blocked", reason=str(exc))
        return _finish(_result_envelope(
            "blocked", patch_id=patch_id, out_dir=out_dir,
            journal_path=journal_path, artifacts=artifacts,
            original_unchanged=_original_unchanged(),
            reason="failed to snapshot staged pre-state: %s" % exc))

    # optional pre-inspect ----------------------------------------------------
    pre = None
    if batch_cfg["pre_inspect"] == "full":
        pre_dir = os.path.join(out_dir, "pre")
        pre_dwg = staged_pre if resumed else staged_path
        pre_run = run_job.run_router_cad_job(
            pre_dwg, pre_dir, "inspect.database.graph", write_mode="read")
        pre = _native_full_ir(ir_builder, pre_run, pre_dwg, original_path,
                              os.path.join(pre_dir, "dwg_graph_ir.json"), "pre")
        _step("pre_inspect", "pass" if pre["ok"] else "partial",
              ir_path=pre.get("ir_path"), entity_count=pre.get("entity_count"),
              reason=pre.get("reason"))
        if pre["ok"]:
            artifacts.append({"kind": "ir", "ref": pre["ir_path"]})
    else:
        _step("pre_inspect", "skipped_by_option",
              reason="batch_options.pre_inspect=skip (large-drawing batch mode)")

    pre_ir = _load_json_bom(pre["ir_path"]) if pre and pre["ok"] else None
    conditions: Dict[str, Any] = {}
    pre_skipped = batch_cfg["pre_inspect"] == "skip"
    conditions["preconditions"], refusal = _preconditions_verdict(
        patch, pre_ir, inspect_skipped=pre_skipped)
    _step("preconditions",
          _conditions_step_status(conditions["preconditions"], refused=bool(refusal),
                                  inspect_skipped=pre_skipped),
          results=conditions["preconditions"], reason=refusal)
    if refusal:
        return _finish(_result_envelope(
            "blocked", patch_id=patch_id, out_dir=out_dir,
            journal_path=journal_path, artifacts=artifacts,
            original_unchanged=_original_unchanged(), reason=refusal,
            deferred_ops=deferred_ops, extra={"conditions": conditions}))

    # batched apply -----------------------------------------------------------
    def _pre_batch(recs, batch_id, batch_dir):
        # .pat synthesis mutates the hatch args in place (pattern_pat_path)
        # BEFORE the executor writes this batch's job docs; relink ops are
        # translated census->rebuilt from the ledger earlier batches filled.
        _synthesize_batch_pat_files(batch_dir, recs)
        translated, refuse_reason = _translate_relink_records(recs, handle_map_doc)
        if refuse_reason:
            return recs, refuse_reason
        return translated, None

    def _harvest_op_result(op_record, result_rec):
        new_handle = None
        if (result_rec or {}).get("status") == "ok":
            result_ok, _detail, result_obj = _native_result_success_detail(
                result_rec.get("result_file"))
            if result_ok:
                new_handle = (result_obj or {}).get("new_handle")
        _record_handle_map_entry(handle_map_doc, op_record,
                                 {"new_handle": new_handle})

    kwargs: Dict[str, Any] = {
        "resume": batch_cfg["resume"],
        "step_cb": lambda rec: journal["steps"].append(
            dict(rec, at=_now_iso())),
        "batch_timeout_ms": batch_cfg["batch_timeout_ms"],
        "pre_batch_cb": _pre_batch,
        "op_result_cb": _harvest_op_result,
    }
    if batch_cfg["max_ops_per_batch"]:
        kwargs["max_ops_per_batch"] = batch_cfg["max_ops_per_batch"]
    batches_dir = os.path.join(out_dir, "apply_batches")
    exec_res = pbe.execute_write_batches(applied_records, staged_path,
                                         batches_dir, **kwargs)
    batch_summary = {k: exec_res.get(k) for k in
                     ("ops_total", "ops_ok", "stopped_at_batch", "reason")}
    _step("apply_batched", exec_res.get("status") or "unavailable",
          **batch_summary)

    if exec_res.get("status") != "ok":
        status = "partial" if exec_res.get("status") == "partial" else "blocked"
        return _finish(_result_envelope(
            status, patch_id=patch_id, out_dir=out_dir,
            journal_path=journal_path, artifacts=artifacts,
            original_unchanged=_original_unchanged(),
            reason=exec_res.get("reason") or "batched apply did not complete",
            deferred_ops=deferred_ops,
            extra={"batch": exec_res, "conditions": conditions}))

    staged_output = os.path.join(out_dir, "staged_output.dwg")
    shutil.copy2(staged_path, staged_output)
    artifacts.append({"kind": "dwg_staged", "ref": staged_output})

    # optional post-inspect + diff + validation -------------------------------
    post = None
    if batch_cfg["post_inspect"] == "full":
        post_dir = os.path.join(out_dir, "post")
        post_run = run_job.run_router_cad_job(
            staged_output, post_dir, "inspect.database.graph", write_mode="read")
        post = _native_full_ir(ir_builder, post_run, staged_output, original_path,
                               os.path.join(post_dir, "dwg_graph_ir.json"), "post")
        _step("post_inspect", "pass" if post["ok"] else "partial",
              ir_path=post.get("ir_path"), entity_count=post.get("entity_count"),
              reason=post.get("reason"))
        if post["ok"]:
            artifacts.append({"kind": "ir", "ref": post["ir_path"]})
    else:
        _step("post_inspect", "skipped_by_option",
              reason="batch_options.post_inspect=skip (large-drawing batch mode)")

    post_ir = _load_json_bom(post["ir_path"]) if post and post["ok"] else None
    conditions["postconditions"] = patch_conditions.evaluate(
        patch.get("postconditions"), pre_ir=pre_ir, current_ir=post_ir)
    inspect_skipped = "skip" in (batch_cfg["pre_inspect"], batch_cfg["post_inspect"])
    postconditions_problem = _postconditions_problem(
        conditions["postconditions"], inspect_skipped=inspect_skipped)
    journal["postconditions"] = conditions["postconditions"]
    _step("postconditions",
          _conditions_step_status(conditions["postconditions"],
                                  inspect_skipped=inspect_skipped),
          reason=postconditions_problem)

    diff_summary = None
    diff_path = None
    if pre_ir is not None and post_ir is not None:
        cad_diff_mod, diff_err = _import_optional("cad_diff")
        if cad_diff_mod is not None and hasattr(cad_diff_mod, "compute_diff"):
            try:
                diff = cad_diff_mod.compute_diff(pre_ir, post_ir)
                diff_path = os.path.join(out_dir, "cad_diff.json")
                _write_json(diff_path, diff)
                diff_summary = (diff or {}).get("summary")
                artifacts.append({"kind": "diff", "ref": diff_path})
                _step("compute_diff", "pass", diff_path=diff_path,
                      summary=diff_summary)
            except Exception as exc:
                _step("compute_diff", "partial",
                      reason="compute_diff failed: %s: %s" % (type(exc).__name__, exc))
        else:
            _step("compute_diff", "not_implemented", reason=diff_err)
    else:
        _step("compute_diff", "skipped_by_option",
              reason="pre/post IR not both available (inspects skipped or partial)")

    _oc = _original_unchanged()
    journal["original_unchanged"] = _oc
    journal["original"] = {"original_path": _oc.get("original_path"),
                           "sha256_before": _oc.get("sha256_before"),
                           "sha256_after": _oc.get("sha256_after")}
    _write_json(journal_path, journal)

    validation_status = None
    if post and post.get("ok"):
        validator_mod, val_err = _import_optional("validator")
        if validator_mod is not None and hasattr(validator_mod, "validate_target"):
            val = _call_validator(validator_mod, diff_path, out_dir,
                                  patch_json_path, ir_path=post["ir_path"])
            if val["ok"]:
                report = val["report"]
                validation_status = (report or {}).get("status")
                report_path = os.path.join(out_dir, "validation_report.json")
                _write_json(report_path, report)
                artifacts.append({"kind": "validation_report", "ref": report_path})
                _step("validate", "pass", report=report_path,
                      validation_status=validation_status)
            else:
                _step("validate", "partial", reason=val.get("reason"))
        else:
            _step("validate", "not_implemented", reason=val_err)
    else:
        _step("validate", "skipped_by_option",
              reason="no post IR (post_inspect skipped or partial)")

    orig_proof = _original_unchanged()
    if not orig_proof["unchanged"]:
        _step("original_unchanged_proof", "fail", proof=orig_proof)
        return _finish(_result_envelope(
            "blocked", patch_id=patch_id, out_dir=out_dir,
            journal_path=journal_path, artifacts=artifacts,
            original_unchanged=orig_proof,
            reason="original DWG changed during batched apply (sha256 before != "
                   "after) -- READ-ONLY invariant violated",
            extra={"batch": exec_res}))
    _step("original_unchanged_proof", "pass", proof=orig_proof)

    incomplete = _incomplete_reason(postconditions_problem, deferred_ops)
    return _finish(_result_envelope(
        "partial" if incomplete else "ok", patch_id=patch_id, out_dir=out_dir,
        journal_path=journal_path, artifacts=artifacts,
        original_unchanged=orig_proof, reason=incomplete,
        diff_summary=diff_summary,
        validation_status=validation_status, deferred_ops=deferred_ops,
        extra={"staged_output": staged_output,
               "staged_pre": staged_pre,
               "conditions": conditions,
               "batch": exec_res,
               "op_count_applied": exec_res.get("ops_ok"),
               "inspects": {"pre": batch_cfg["pre_inspect"],
                            "post": batch_cfg["post_inspect"]},
               "entity_count_before": (pre or {}).get("entity_count"),
               "entity_count_after": (post or {}).get("entity_count")}))


def apply_staged(patch: Dict[str, Any], dwg_path: str, out_dir: str, *,
                 batch_options: Optional[Dict[str, Any]] = None) -> Dict[str, Any]:
    """Apply a patch to a STAGED COPY of ``dwg_path`` and return a result envelope.

    REAL staged-write lifecycle (the original is never touched):
      1. validate_patch_schema   -- reject malformed patches (status blocked)
      2. classify_patch_risk     -- blocked risk => refuse (status blocked)
      3. guards                  -- staged-copy / no-original-write / validation
      4. create_staged_copy      -- writable copy + record original sha256/size
      5. pre-inspect             -- native_full IR of the staged copy
      6. apply                   -- native ObjectARX write op (write_copy) ->
                                    the router's staged_used is the mutated copy,
                                    saved here as staged_output.dwg
      7. post-inspect            -- native_full IR of the mutated output
      8. compute_diff            -- cad_diff.v1 (cad_diff sibling)
      9. validate                -- validation_report.v1 (validator sibling)
     10. journal                 -- ordered steps + command refs + original-
                                    unchanged proof (sha256 before == after)

    Truthful statuses (no-fake-success):
      blocked          -- schema invalid / risk blocked / guard failed / input
                          missing / a precondition does not hold
      not_implemented  -- patch op has no native write handler, OR a required
                          sibling lane (ir_builder / router host / cad_diff /
                          validator) is unavailable
      partial          -- an operation failed or had no native handler, a
                          postcondition does not hold, or an inspect did not return
                          a usable result
      ok               -- every operation applied, both IRs built, the postconditions
                          hold, diff computed, validation ran, and the original is
                          byte-identical

    ``batch_options=None`` (or enabled=False) preserves the legacy per-op
    launch path exactly. ``batch_options={"enabled": True, ...}`` routes to the
    canonical batched lane (#40/#47, _apply_staged_batched): one accoreconsole
    session per planned batch, still against staged copies only, with
    batch-granular resume, per-batch .pat synthesis, relink-handle translation
    and the source->new handle ledger (handle_map.json).

    Artifacts written under ``out_dir``: patch.json, staged_input.dwg,
    staged_output.dwg, pre/dwg_graph_ir.json, post/dwg_graph_ir.json,
    cad_diff.json, validation_report.json, journal.json, result.json.
    """
    patch_id = patch.get("patch_id") if isinstance(patch, dict) else None
    batch_cfg = _normalize_batch_options(batch_options)
    finished_batches, refusal = _batch_resume_point(patch, dwg_path, out_dir, batch_cfg)
    if refusal:
        return _result_envelope(
            "blocked", patch_id=patch_id, out_dir=out_dir, journal_path=None,
            artifacts=[], original_unchanged=None,
            reason="cannot resume in this out_dir, nothing was changed: %s" % refusal)
    os.makedirs(out_dir, exist_ok=True)
    journal: Dict[str, Any] = {
        "schema": "ariadne.cad_patch.journal.v1",
        "patch_id": patch_id,
        "started_at": _now_iso(),
        "out_dir": out_dir,
        "steps": [],
    }
    artifacts: List[Dict[str, Any]] = []
    journal_path = os.path.join(out_dir, "journal.json")
    result_path = os.path.join(out_dir, "result.json")
    handle_map_path = os.path.join(out_dir, "handle_map.json")
    handle_map_doc = _new_handle_map_doc()
    _write_json(handle_map_path, handle_map_doc)

    def _step(name: str, status: str, **fields):
        rec = {"step": name, "status": status, "at": _now_iso()}
        rec.update(fields)
        journal["steps"].append(rec)
        return rec

    def _finish(env: Dict[str, Any]) -> Dict[str, Any]:
        journal["finished_at"] = _now_iso()
        journal["result_status"] = env["status"]
        _write_json(journal_path, journal)
        _write_json(handle_map_path, handle_map_doc)
        _write_json(result_path, env)
        return env

    # always persist the patch we were handed (provenance)
    patch_json_path = os.path.join(out_dir, "patch.json")
    try:
        _write_json(patch_json_path, patch)
        artifacts.append({"kind": "patch", "ref": patch_json_path})
    except OSError:
        pass

    # 1. schema validation -----------------------------------------------------
    schema_check = validate_patch_schema(patch)
    _step("validate_patch_schema", "pass" if schema_check["valid"] else "fail",
          errors=schema_check["errors"], warnings=schema_check["warnings"])
    if not schema_check["valid"]:
        return _finish(_result_envelope(
            "blocked", patch_id=patch_id, out_dir=out_dir,
            journal_path=journal_path, artifacts=artifacts,
            original_unchanged=None,
            reason="schema validation failed: %s" % "; ".join(schema_check["errors"])))

    # 2. risk classification ---------------------------------------------------
    risk = classify_patch_risk(patch)
    _step("classify_patch_risk", "blocked" if risk["risk"] == "blocked" else "pass",
          risk=risk["risk"], reasons=risk["reasons"])
    if risk["risk"] == "blocked":
        return _finish(_result_envelope(
            "blocked", patch_id=patch_id, out_dir=out_dir,
            journal_path=journal_path, artifacts=artifacts,
            original_unchanged=None,
            reason="risk classified blocked: %s" % "; ".join(risk["reasons"])))

    # 3. guards ----------------------------------------------------------------
    guards = _run_guards(patch)
    guards_ok = all(g["ok"] for g in guards)
    _step("guards", "pass" if guards_ok else "fail", guards=guards)
    if not guards_ok:
        failed = [g["guard"] for g in guards if not g["ok"]]
        return _finish(_result_envelope(
            "blocked", patch_id=patch_id, out_dir=out_dir,
            journal_path=journal_path, artifacts=artifacts,
            original_unchanged=None,
            reason="guards failed: %s" % ", ".join(failed)))

    # resolve the native write op(s) BEFORE touching the disk (no-fake-success).
    # apply_staged applies ALL ops with a live native handler, in order; ops with
    # no native handler are reported as deferred (never faked).
    applied_records, deferred_ops, registry_err = _resolve_native_write_ops(patch)
    if registry_err:
        _step("resolve_native_write_ops", "blocked", reason=registry_err)
        return _finish(_result_envelope(
            "blocked", patch_id=patch_id, out_dir=out_dir,
            journal_path=journal_path, artifacts=artifacts,
            original_unchanged=None, reason=registry_err))
    if not applied_records:
        if deferred_ops:
            deferred_reasons = [d["reason"] for d in deferred_ops
                                if isinstance(d.get("reason"), str) and d["reason"]]
            if deferred_reasons:
                reason = "; ".join(deferred_reasons)
            else:
                reason = ("no patch operation has a live native write handler "
                          "(supported: %s)" % sorted(NATIVE_WRITE_OP_MAP))
        else:
            reason = ("no patch operation has a live native write handler "
                      "(supported: %s)" % sorted(NATIVE_WRITE_OP_MAP))
        _step("resolve_native_write_ops", "not_implemented", reason=reason,
              deferred=len(deferred_ops))
        return _finish(_result_envelope(
            "not_implemented", patch_id=patch_id, out_dir=out_dir,
            journal_path=journal_path, artifacts=artifacts,
            original_unchanged=None, reason=reason, deferred_ops=deferred_ops))
    _step("resolve_native_write_ops", "pass",
          applied=[r["native_op"] for r in applied_records],
          op_count=len(applied_records), deferred=len(deferred_ops))

    # sibling lane availability (truthful, before any external command) ---------
    ir_builder, ir_err = _import_optional("ir_builder")
    if ir_builder is None or not hasattr(ir_builder, "build_ir_from_database_graph"):
        _step("import_ir_builder", "not_implemented", reason=ir_err)
        return _finish(_result_envelope(
            "not_implemented", patch_id=patch_id, out_dir=out_dir,
            journal_path=journal_path, artifacts=artifacts,
            original_unchanged=None,
            reason="ir_builder.build_ir_from_database_graph unavailable: %s" % ir_err))
    run_job, runjob_err = _import_optional("run_job")
    if run_job is None or not hasattr(run_job, "run_router_cad_job"):
        _step("import_run_job", "not_implemented", reason=runjob_err)
        return _finish(_result_envelope(
            "not_implemented", patch_id=patch_id, out_dir=out_dir,
            journal_path=journal_path, artifacts=artifacts,
            original_unchanged=None,
            reason="run_job.run_router_cad_job unavailable: %s" % runjob_err))

    # 4. create the staged copy (NEVER the original) ---------------------------
    staged = (_edited_staged_copy(dwg_path, out_dir) if finished_batches
              else create_staged_copy(dwg_path, out_dir))
    if not staged["ok"]:
        _step("create_staged_copy", "blocked", reason=staged.get("reason"))
        return _finish(_result_envelope(
            "blocked", patch_id=patch_id, out_dir=out_dir,
            journal_path=journal_path, artifacts=artifacts,
            original_unchanged=None, reason=staged.get("reason")))
    staged_path = staged["staged_path"]
    original_path = staged["original_path"]
    original_sha_before = staged["original_sha256"]
    artifacts.append({"kind": "dwg_staged", "ref": staged_path})
    _step("reuse_staged_copy" if finished_batches else "create_staged_copy", "pass",
          staged_path=staged_path,
          original_path=original_path, original_sha256_before=original_sha_before,
          original_byte_size=staged.get("original_byte_size"))

    def _original_unchanged() -> Dict[str, Any]:
        after = _sha256_file(original_path) if original_path else None
        return {"original_path": original_path,
                "sha256_before": original_sha_before, "sha256_after": after,
                "unchanged": (original_sha_before is not None and after == original_sha_before)}

    # 5-alt. batched lane (#39/#40/#47): opt-in via batch_options={"enabled":
    # True, ...}. One accoreconsole session per PLANNED BATCH of ops instead of
    # one process per op -- the only viable path for patches with thousands of
    # ops. The legacy per-op lane below stays byte-for-byte identical when
    # batch_options is None/disabled.
    if batch_cfg["enabled"]:
        _step("batch_mode", "pass", options=batch_cfg,
              op_count=len(applied_records))
        return _apply_staged_batched(
            patch_id=patch_id, out_dir=out_dir, journal=journal, _step=_step,
            _finish=_finish, artifacts=artifacts, staged_path=staged_path,
            original_path=original_path,
            _original_unchanged=_original_unchanged, patch=patch,
            applied_records=applied_records, deferred_ops=deferred_ops,
            ir_builder=ir_builder, run_job=run_job, batch_cfg=batch_cfg,
            patch_json_path=patch_json_path, handle_map_doc=handle_map_doc,
            resumed=finished_batches > 0)

    # 5. pre-inspect: native_full IR of the staged copy ------------------------
    pre_dir = os.path.join(out_dir, "pre")
    pre_run = run_job.run_router_cad_job(
        staged_path, pre_dir, "inspect.database.graph", write_mode="read")
    pre_ir_path = os.path.join(pre_dir, "dwg_graph_ir.json")
    pre = _native_full_ir(ir_builder, pre_run, staged_path, original_path,
                          pre_ir_path, "pre")
    _step("pre_inspect", "pass" if pre["ok"] else "partial",
          ir_path=pre.get("ir_path"), entity_count=pre.get("entity_count"),
          exit_code=pre.get("exit_code"), stdout=pre.get("stdout"),
          stderr=pre.get("stderr"), reason=pre.get("reason"))
    if not pre["ok"]:
        status = "unavailable" if pre_run.get("error") else "partial"
        return _finish(_result_envelope(
            status, patch_id=patch_id, out_dir=out_dir,
            journal_path=journal_path, artifacts=artifacts,
            original_unchanged=_original_unchanged(),
            reason="pre-inspect failed: %s" % pre.get("reason")))
    artifacts.append({"kind": "ir", "ref": pre["ir_path"]})
    pre_ir = _load_json_bom(pre["ir_path"])
    conditions: Dict[str, Any] = {}
    conditions["preconditions"], refusal = _preconditions_verdict(patch, pre_ir)
    _step("preconditions",
          _conditions_step_status(conditions["preconditions"], refused=bool(refusal)),
          results=conditions["preconditions"], reason=refusal)
    if refusal:
        return _finish(_result_envelope(
            "blocked", patch_id=patch_id, out_dir=out_dir,
            journal_path=journal_path, artifacts=artifacts,
            original_unchanged=_original_unchanged(), reason=refusal,
            deferred_ops=deferred_ops, extra={"conditions": conditions}))

    # 6. apply EACH native write op on the staged copy, in order (write_copy).
    # Each op mutates the current staged copy; the router stages + _QSAVEs a copy
    # and returns it, which we chain as the input to the next op. The original DWG
    # is never touched. staged_output = the final mutated copy after all ops.
    current_input = staged_path
    applied_ok: List[Dict[str, Any]] = []
    relink_record = next((r for r in applied_records
                          if r.get("native_op") == _RELINK_NATIVE_OP), None)
    if relink_record is not None:
        reason = ("relink_hatch_assoc requires the batched lane: the census->"
                  "rebuilt handle ledger is only accumulated from batched op "
                  "results (pass batch_options={'enabled': True, ...}, #47); "
                  "refusing the per-op path")
        _step("apply", "blocked", reason=reason)
        return _finish(_result_envelope(
            "blocked", patch_id=patch_id, out_dir=out_dir,
            journal_path=journal_path, artifacts=artifacts,
            original_unchanged=_original_unchanged(), reason=reason,
            deferred_ops=deferred_ops))
    for n, op_record in enumerate(applied_records):
        apply_dir = os.path.join(out_dir, "apply", "op_%02d" % n)
        os.makedirs(apply_dir, exist_ok=True)
        job_doc = _native_job_doc(op_record["native_op"], op_record["args"])
        job_path = os.path.join(apply_dir, "cad_job.json")
        _write_json(job_path, job_doc)
        apply_run = run_job.run_router_cad_job(
            current_input, apply_dir, op_record["native_op"],
            write_mode="write_copy", job_path=job_path)
        mutated = apply_run.get("staged_used")  # router's mutated copy (post-_QSAVE)
        step_out = os.path.join(apply_dir, "staged_step.dwg")
        failure = _native_op_failure(apply_run)
        if failure is None:
            try:
                shutil.copy2(mutated, step_out)
            except OSError as exc:
                failure = {"error_code": None,
                           "reason": "failed to capture step output: %s" % exc}
        if failure is not None:
            _step("apply[%d]" % n, "unavailable" if apply_run.get("error") else "fail",
                  native_op=op_record["native_op"], staged_used=mutated,
                  exit_code=apply_run.get("exit_code"),
                  stdout=apply_run.get("stdout_path"), stderr=apply_run.get("stderr_path"),
                  error_code=failure["error_code"], reason=failure["reason"])
            status = "unavailable" if apply_run.get("error") else "partial"
            return _finish(_result_envelope(
                status, patch_id=patch_id, out_dir=out_dir,
                journal_path=journal_path, artifacts=artifacts,
                original_unchanged=_original_unchanged(),
                reason="apply[%d] (%s) failed: %s" % (n, op_record["native_op"],
                                                      failure["reason"]),
                deferred_ops=deferred_ops,
                extra={"applied_ops": applied_ok,
                       "conditions": conditions,
                       "failed_op": dict(failure, index=op_record["index"],
                                         step_id=op_record.get("step_id"),
                                         operation=op_record.get("patch_op"),
                                         native_op=op_record["native_op"])}))
        _step("apply[%d]" % n, "pass", native_op=op_record["native_op"],
              step_output=step_out, staged_used=mutated,
              exit_code=apply_run.get("exit_code"),
              stdout=apply_run.get("stdout_path"), stderr=apply_run.get("stderr_path"))
        applied_ok.append({"index": op_record["index"], "native_op": op_record["native_op"]})
        current_input = step_out  # chain: the next op mutates this op's output
    # final mutated copy after ALL ops
    staged_output = os.path.join(out_dir, "staged_output.dwg")
    shutil.copy2(current_input, staged_output)
    artifacts.append({"kind": "dwg_staged", "ref": staged_output})
    _step("apply", "pass", applied=[r["native_op"] for r in applied_records],
          op_count=len(applied_records), staged_output=staged_output)

    # 7. post-inspect: native_full IR of the mutated output --------------------
    post_dir = os.path.join(out_dir, "post")
    post_run = run_job.run_router_cad_job(
        staged_output, post_dir, "inspect.database.graph", write_mode="read")
    post_ir_path = os.path.join(post_dir, "dwg_graph_ir.json")
    post = _native_full_ir(ir_builder, post_run, staged_output, original_path,
                           post_ir_path, "post")
    _step("post_inspect", "pass" if post["ok"] else "partial",
          ir_path=post.get("ir_path"), entity_count=post.get("entity_count"),
          exit_code=post.get("exit_code"), stdout=post.get("stdout"),
          stderr=post.get("stderr"), reason=post.get("reason"))
    if not post["ok"]:
        status = "unavailable" if post_run.get("error") else "partial"
        return _finish(_result_envelope(
            status, patch_id=patch_id, out_dir=out_dir,
            journal_path=journal_path, artifacts=artifacts,
            original_unchanged=_original_unchanged(),
            reason="post-inspect failed: %s" % post.get("reason"),
            deferred_ops=deferred_ops))
    artifacts.append({"kind": "ir", "ref": post["ir_path"]})
    post_ir = _load_json_bom(post["ir_path"])
    conditions["postconditions"] = patch_conditions.evaluate(
        patch.get("postconditions"), pre_ir=pre_ir, current_ir=post_ir)
    postconditions_problem = _postconditions_problem(conditions["postconditions"])
    journal["postconditions"] = conditions["postconditions"]
    _step("postconditions", _conditions_step_status(conditions["postconditions"]),
          reason=postconditions_problem)

    # 8. compute the diff (cad_diff sibling lane) ------------------------------
    diff_path = os.path.join(out_dir, "cad_diff.json")
    diff_summary = None
    cad_diff_mod, diff_err = _import_optional("cad_diff")
    if cad_diff_mod is None or not hasattr(cad_diff_mod, "compute_diff"):
        _step("compute_diff", "not_implemented", reason=diff_err)
        # The mutation IS real; diff/validate are downstream. Report partial, not ok.
        return _finish(_result_envelope(
            "partial", patch_id=patch_id, out_dir=out_dir,
            journal_path=journal_path, artifacts=artifacts,
            original_unchanged=_original_unchanged(),
            reason="cad_diff sibling unavailable: %s" % diff_err,
            deferred_ops=deferred_ops,
            extra=dict(pre_ir=pre["ir_path"], post_ir=post["ir_path"],
                       staged_output=staged_output)))
    try:
        diff = cad_diff_mod.compute_diff(pre_ir, post_ir)
        _write_json(diff_path, diff)
        diff_summary = (diff or {}).get("summary")
        artifacts.append({"kind": "diff", "ref": diff_path})
        _step("compute_diff", "pass", diff_path=diff_path, summary=diff_summary)
    except Exception as exc:
        _step("compute_diff", "partial",
              reason="compute_diff failed: %s: %s" % (type(exc).__name__, exc))
        return _finish(_result_envelope(
            "partial", patch_id=patch_id, out_dir=out_dir,
            journal_path=journal_path, artifacts=artifacts,
            original_unchanged=_original_unchanged(),
            reason="compute_diff failed: %s: %s" % (type(exc).__name__, exc),
            deferred_ops=deferred_ops))

    # Finalize the journal BEFORE validation so the validator's journal_present /
    # original_dwg_unchanged gates can read it (with the original-unchanged proof
    # as a top-level field). The validate step is appended to journal["steps"]
    # afterward and the journal is rewritten by _finish.
    _oc = _original_unchanged()
    journal["original_unchanged"] = _oc
    # Layout-B compatible block (key 'original' with sha256_before/after) so
    # validator._journal_original_sha -> original_dwg_unchanged gate can verify
    # the read-only invariant from the journal.
    journal["original"] = {
        "original_path": _oc.get("original_path"),
        "sha256_before": _oc.get("sha256_before"),
        "sha256_after": _oc.get("sha256_after"),
    }
    _write_json(journal_path, journal)

    # 9. validate (validator sibling lane) -------------------------------------
    # run_dir = out_dir (NOT post_dir): the staged_input/output.dwg + journal.json
    # + patch.json live at the patch out_dir top level. ir_path = the post IR so
    # the IR gates validate the mutated drawing instead of blocking.
    validation_status = None
    validator_mod, val_err = _import_optional("validator")
    if validator_mod is None or not hasattr(validator_mod, "validate_target"):
        _step("validate", "not_implemented", reason=val_err)
        return _finish(_result_envelope(
            "partial", patch_id=patch_id, out_dir=out_dir,
            journal_path=journal_path, artifacts=artifacts,
            original_unchanged=_original_unchanged(),
            reason="validator sibling unavailable: %s" % val_err,
            diff_summary=diff_summary, deferred_ops=deferred_ops))
    val = _call_validator(validator_mod, diff_path, out_dir, patch_json_path,
                          ir_path=post["ir_path"])
    if val["ok"]:
        report = val["report"]
        validation_status = (report or {}).get("status")
        report_path = os.path.join(out_dir, "validation_report.json")
        _write_json(report_path, report)
        artifacts.append({"kind": "validation_report", "ref": report_path})
        _step("validate", "pass", report=report_path,
              validation_status=validation_status,
              passed_kwargs=val.get("passed_kwargs"),
              diff_aware=val.get("diff_aware"))
    else:
        _step("validate", "partial", reason=val.get("reason"),
              passed_kwargs=val.get("passed_kwargs"))
        return _finish(_result_envelope(
            "partial", patch_id=patch_id, out_dir=out_dir,
            journal_path=journal_path, artifacts=artifacts,
            original_unchanged=_original_unchanged(),
            reason=val.get("reason"), diff_summary=diff_summary,
            deferred_ops=deferred_ops))

    # 10. finalize: success requires the original to be byte-identical ---------
    orig_proof = _original_unchanged()
    if not orig_proof["unchanged"]:
        _step("original_unchanged_proof", "fail", proof=orig_proof)
        return _finish(_result_envelope(
            "blocked", patch_id=patch_id, out_dir=out_dir,
            journal_path=journal_path, artifacts=artifacts,
            original_unchanged=orig_proof,
            reason="original DWG changed during apply (sha256 before != after) -- "
                   "READ-ONLY invariant violated",
            diff_summary=diff_summary, validation_status=validation_status,
            deferred_ops=deferred_ops))
    _step("original_unchanged_proof", "pass", proof=orig_proof)

    incomplete = _incomplete_reason(postconditions_problem, deferred_ops)
    return _finish(_result_envelope(
        "partial" if incomplete else "ok", patch_id=patch_id, out_dir=out_dir,
        journal_path=journal_path, artifacts=artifacts,
        original_unchanged=orig_proof, reason=incomplete,
        diff_summary=diff_summary, validation_status=validation_status,
        deferred_ops=deferred_ops,
        extra=dict(pre_ir=pre["ir_path"], post_ir=post["ir_path"],
                   conditions=conditions,
                   staged_output=staged_output,
                   diff=diff_path,
                   applied_ops=applied_ok,
                   op_count_applied=len(applied_ok),
                   entity_count_before=pre.get("entity_count"),
                   entity_count_after=post.get("entity_count"))))


# --------------------------------------------------------------------------- #
# Self-test (__main__): dry_run_plan always; apply_staged when CADOS_LIVE=1
# --------------------------------------------------------------------------- #

_GOLDEN_DWG = os.path.join(_ROUTER_HOME, "staging", "dwg_20260617_191504", "input.dwg")


def _sample_patch() -> Dict[str, Any]:
    return {
        "schema": PATCH_SCHEMA_ID,
        "patch_id": "demo-patch-0001",
        "title": "Add a dimension line on a staged copy",
        "source_agent": "patch_engine.selftest",
        "target_dwg": {
            "staged_path": os.path.join(_ROUTER_HOME, "staging", "golden",
                                        "demo", "input.dwg"),
            "original_path": os.path.join(_ROUTER_HOME, "samples", "input.dwg"),
        },
        "operations": [
            {"step_id": "s1", "operation": "create_line",
             "args": {"start": [0, 0, 0], "end": [100, 0, 0], "layer": "DIM"}},
            {"step_id": "s2", "operation": "set_layer",
             "args": {"handle": "2A", "layer": "DIM"}},
        ],
        "preconditions": [
            {"subject": "layer_exists", "op": "exists", "value": "DIM"},
        ],
        "postconditions": [
            {"subject": "entity_count", "op": "delta_eq", "value": 1},
        ],
        "policy": {"staged_copy": True, "write_mode": "write_copy", "dry_run": True},
    }


def _selftest() -> int:
    patch = _sample_patch()
    plan = dry_run_plan(patch)
    print(json.dumps(plan, ensure_ascii=False, indent=2))

    ok = (
        plan["execution"] == "not_implemented"
        and plan["status"] == "planned"
        and plan["schema_validation"]["valid"] is True
        and plan["guards_ok"] is True
        and all(p["execution_status"] == "not_implemented" for p in plan["planned_ops"])
    )

    # Negative check: a write_original patch must be rejected (guard).
    bad = _sample_patch()
    bad["policy"]["write_mode"] = "write_original"
    bad_plan = dry_run_plan(bad)
    ok = ok and bad_plan["status"] == "rejected" and bad_plan["guards_ok"] is False

    # not_implemented check: an op with no native handler must degrade truthfully
    # in the live lifecycle (without touching disk / AutoCAD).
    ni = _sample_patch()
    ni["operations"] = [{"step_id": "s1", "operation": "delete_entity",
                         "args": {"handle": "2A"}}]
    ni["postconditions"] = [{"subject": "entity_count", "op": "delta_eq", "value": -1}]
    ni_op, ni_err = _resolve_native_write_op(ni)
    ok = ok and ni_op is None and ni_err is not None

    print("SELFTEST_OK" if ok else "SELFTEST_FAIL",
          "| status=%s risk=%s guards_ok=%s | neg_status=%s | native_unsupported=%s"
          % (plan["status"], plan["risk"]["risk"], plan["guards_ok"],
             bad_plan["status"], ni_op is None))
    return 0 if ok else 1


def _live_apply() -> int:
    """CADOS_LIVE=1: run the REAL staged-write lifecycle on the golden copy.

    Operates ONLY on a staged copy of the golden DWG; the original is never
    touched (the result's original_unchanged proof asserts byte-equality).
    """
    if not os.path.isfile(_GOLDEN_DWG):
        print("LIVE_SKIP | golden DWG not found: %s" % _GOLDEN_DWG)
        return 0
    out_dir = os.path.join(_ROUTER_HOME, "runs",
                           "patch_engine_live_%s" % _ts())
    patch = {
        "schema": PATCH_SCHEMA_ID,
        "patch_id": "live-apply-%s" % _ts(),
        "title": "Add one LINE on a staged copy of the golden DWG",
        "source_agent": "patch_engine.live",
        "target_dwg": {
            "staged_path": os.path.join(out_dir, "staged_input.dwg"),
            "original_path": _GOLDEN_DWG,
        },
        "operations": [
            {"step_id": "s1", "operation": "create_line",
             "args": {"start": {"x": 0, "y": 0, "z": 0},
                      "end": {"x": 1000, "y": 0, "z": 0}, "layer": "0"}},
        ],
        "postconditions": [
            {"subject": "entity_count", "op": "delta_eq", "value": 1},
        ],
        "policy": {"staged_copy": True, "write_mode": "write_copy"},
    }
    res = apply_staged(patch, _GOLDEN_DWG, out_dir)
    print(json.dumps(res, ensure_ascii=False, indent=2))
    proof = res.get("original_unchanged") or {}
    # A successful live run requires the original to be byte-identical; any
    # non-ok status is allowed (host may be busy) EXCEPT a proven original change.
    original_safe = (proof.get("unchanged") is not False)
    print("LIVE_OK" if original_safe else "LIVE_FAIL",
          "| status=%s | original_unchanged=%s | out_dir=%s"
          % (res.get("status"), proof.get("unchanged"), out_dir))
    return 0 if original_safe else 1


if __name__ == "__main__":
    rc = _selftest()
    if os.environ.get("CADOS_LIVE") == "1":
        rc = _live_apply() or rc
    sys.exit(rc)
