#!/usr/bin/env python3

from __future__ import annotations

from bisect import bisect_left, bisect_right
from heapq import heapify, heappop
import json
import hashlib
import os
import sys
from typing import Any, Dict, List, Optional, Tuple


from places import LAB, ROOT
_ROUTER_HOME = str(ROOT)

from xdata_blocks import rows_of

DIFF_SCHEMA_ID = "autocad_mcp.cad_diff.v1"
IR_SCHEMA_ID = "autocad_mcp.dwg_graph_ir.v1"

_JSON_ENCODING = "utf-8-sig"

_SCALAR_COMPARE_FIELDS = ("layer", "dxf_name")

DEFAULT_GEOMETRY_TOLERANCE = 1e-6

DEFAULT_ANGLE_TOLERANCE = 1e-9
DEFAULT_SCALE_TOLERANCE = 1e-9
LARGE_COORDINATE_THRESHOLD = 1.0e6
LARGE_COORDINATE_RELATIVE_TOLERANCE = 1e-9

MODELSPACE_ENTITIES_ONLY = "modelspace_entities_only"
FULL_DATABASE = "full_database"
VALID_DIFF_SCOPES = (MODELSPACE_ENTITIES_ONLY, FULL_DATABASE)
_DIFF_SCOPE_CONFIG_PATH = os.path.join(LAB, "config", "diff_scope.json")


def _import_optional(module_name: str):
    try:
        return __import__(module_name)
    except Exception:
        return None


def load_ir(path) -> Dict[str, Any]:
    with open(path, "r", encoding=_JSON_ENCODING) as fh:
        return json.load(fh)


def load_diff(path) -> Dict[str, Any]:
    with open(path, "r", encoding=_JSON_ENCODING) as fh:
        return json.load(fh)


class DiffConformanceError(ValueError):
    pass


_DIFF_SCHEMA_PATH = os.path.join(_ROUTER_HOME, "schemas", "cad_diff.v1.schema.json")


def validate_diff(diff: Dict[str, Any]) -> Tuple[bool, str, List[str]]:
    errors: List[str] = []
    try:
        import jsonschema
        with open(_DIFF_SCHEMA_PATH, "r", encoding=_JSON_ENCODING) as fh:
            schema = json.load(fh)
        validator = jsonschema.Draft7Validator(schema)
        errors = [
            "%s: %s" % ("/".join(str(p) for p in e.path), e.message)
            for e in sorted(validator.iter_errors(diff), key=lambda e: list(e.path))
        ]
        return (len(errors) == 0, "jsonschema", errors[:20])
    except ImportError:
        for key in ("schema", "diff_id", "before_ref", "after_ref",
                    "changed_handles", "summary", "diagnostics"):
            if key not in diff:
                errors.append("missing required key: %s" % key)
        if diff.get("schema") != DIFF_SCHEMA_ID:
            errors.append("schema const mismatch: %r" % diff.get("schema"))
        for i, rec in enumerate(diff.get("changed_handles") or []):
            if not isinstance(rec, dict):
                errors.append("changed_handles[%d] is not an object" % i)
                continue
            handle = rec.get("handle")
            if not isinstance(handle, str) or not handle.strip():
                errors.append("changed_handles[%d] missing a usable handle" % i)
            change = rec.get("change")
            if change not in ("added", "removed", "modified"):
                errors.append(
                    "changed_handles[%d] change must be one of "
                    "added/removed/modified, got %r" % (i, change))
        summ = diff.get("summary") or {}
        for key in ("added", "removed", "modified"):
            if key not in summ:
                errors.append("summary missing required key: %s" % key)
                continue
            val = summ.get(key)
            if isinstance(val, bool) or not isinstance(val, int) or val < 0:
                errors.append(
                    "summary.%s must be a non-negative int, got %r" % (key, val))
        return (len(errors) == 0, "structural", errors[:20])


def assert_diff_conforms(diff: Dict[str, Any]) -> bool:
    ok, method, errors = validate_diff(diff)
    if not ok:
        raise DiffConformanceError(
            "cad_diff.v1 conformance FAILED (%s); %d error(s): %s"
            % (method, len(errors), "; ".join(errors[:8])))
    return True


def write_diff(diff: Dict[str, Any], path, *, enforce_schema: bool = True) -> str:
    if enforce_schema and isinstance(diff, dict) and diff.get("schema") == DIFF_SCHEMA_ID:
        assert_diff_conforms(diff)
    parent = os.path.dirname(os.path.abspath(path))
    if parent and not os.path.isdir(parent):
        os.makedirs(parent, exist_ok=True)
    with open(path, "w", encoding="utf-8") as fh:
        fh.write(json.dumps(diff, ensure_ascii=False, indent=2))
        fh.write("\n")
    return str(path)


def index_entities_by_handle(ir: Dict[str, Any]) -> Tuple[Dict[str, Dict[str, Any]], List[str]]:
    by_handle: Dict[str, Dict[str, Any]] = {}
    problems: List[str] = []
    entities = ir.get("entities")
    if not isinstance(entities, list):
        problems.append("entities[] missing or not a list")
        return by_handle, problems
    for i, ent in enumerate(entities):
        if not isinstance(ent, dict):
            problems.append("entity at index %d is not an object" % i)
            continue
        handle = ent.get("handle")
        if not isinstance(handle, str) or not handle.strip():
            problems.append("entity at index %d has no usable handle (cannot join)" % i)
            continue
        if handle in by_handle:
            problems.append("duplicate handle %r (later occurrence kept)" % handle)
        by_handle[handle] = ent
    return by_handle, problems


def load_diff_scope_config() -> Dict[str, Any]:
    try:
        with open(_DIFF_SCOPE_CONFIG_PATH, "r", encoding=_JSON_ENCODING) as fh:
            cfg = json.load(fh)
        if isinstance(cfg, dict) and cfg.get("default_scope") in VALID_DIFF_SCOPES:
            return cfg
    except Exception:
        pass
    return {"default_scope": MODELSPACE_ENTITIES_ONLY, "freeze_scope": FULL_DATABASE}


def _resolve_diff_scope(diff_scope: Optional[str]) -> str:
    scope = diff_scope or load_diff_scope_config().get("default_scope", MODELSPACE_ENTITIES_ONLY)
    if scope not in VALID_DIFF_SCOPES:
        raise ValueError("diff_scope must be one of %s, got %r" % (VALID_DIFF_SCOPES, scope))
    return scope


def _build_seed_baseline_masks(mask: Optional[List[Dict[str, Any]]],
                                profile: Dict[str, Any]
                               ) -> Tuple[set, set]:
    exact: set = set()
    wildcard: set = set()
    for m in (mask or []):
        if not isinstance(m, dict):
            continue
        if "geometry" in m:
            exact.add(_canonical(_geometry_fingerprint(m, profile)))
        else:
            wildcard.add((m.get("dxf_name"), m.get("layer")))
    return exact, wildcard


def _apply_diff_scope(ir: Dict[str, Any], scope: str,
                       seed_baseline_mask: Optional[List[Dict[str, Any]]],
                       profile: Dict[str, Any]
                      ) -> Tuple[Dict[str, Any], int]:
    ir = ir or {}
    entities = [e for e in (ir.get("entities") or []) if isinstance(e, dict)]

    if scope == FULL_DATABASE:
        exact, wildcard = _build_seed_baseline_masks(seed_baseline_mask, profile)
        if exact or wildcard:
            kept: List[Dict[str, Any]] = []
            excluded = 0
            for e in entities:
                if ((e.get("dxf_name"), e.get("layer")) in wildcard
                        or _canonical(_geometry_fingerprint(e, profile)) in exact):
                    excluded += 1
                else:
                    kept.append(e)
            entities = kept
        else:
            excluded = 0
    else:
        kept = [e for e in entities if (e.get("space") or "model") == "model"]
        excluded = len(entities) - len(kept)
        entities = kept

    scoped = dict(ir)
    scoped["entities"] = entities
    return scoped, excluded


def _canonical(value: Any) -> Any:
    if isinstance(value, dict):
        return tuple(sorted((k, _canonical(v)) for k, v in value.items()))
    if isinstance(value, (list, tuple)):
        return tuple(_canonical(v) for v in value)
    return value


def _bbox_changed(pre: Any, post: Any) -> bool:
    return _canonical(pre) != _canonical(post)


def _geometry_changed(pre: Any, post: Any) -> bool:
    return _canonical(pre) != _canonical(post)


def _changed_geometry_keys(pre_geom: Any, post_geom: Any) -> List[str]:
    if not isinstance(pre_geom, dict) or not isinstance(post_geom, dict):
        return ["geometry"]
    keys = set(pre_geom.keys()) | set(post_geom.keys())
    changed: List[str] = []
    for k in keys:
        if _canonical(pre_geom.get(k)) != _canonical(post_geom.get(k)):
            changed.append("geometry.%s" % k)
    return sorted(changed) if changed else []


def _canonical_xdata(entity: Dict[str, Any]) -> List[Any]:
    return sorted(((str(block.get("app")), _canonical(rows_of(block)))
                   for block in entity.get("xdata") or [] if isinstance(block, dict)),
                  key=repr)


def classify_change(pre_entity: Dict[str, Any], post_entity: Dict[str, Any]) -> List[str]:
    if not isinstance(pre_entity, dict) or not isinstance(post_entity, dict):
        return []
    changed: List[str] = []
    for field in _SCALAR_COMPARE_FIELDS:
        if pre_entity.get(field) != post_entity.get(field):
            changed.append(field)
    if _bbox_changed(pre_entity.get("bbox"), post_entity.get("bbox")):
        changed.append("bbox")
    if _geometry_changed(pre_entity.get("geometry"), post_entity.get("geometry")):
        changed.append("geometry")
        changed.extend(_changed_geometry_keys(
            pre_entity.get("geometry"), post_entity.get("geometry")))
    if _canonical_xdata(pre_entity) != _canonical_xdata(post_entity):
        changed.append("xdata")
    return sorted(set(changed))


def _field_delta(pre_entity: Dict[str, Any], post_entity: Dict[str, Any],
                 changed_fields: List[str]) -> List[Dict[str, Any]]:
    top_fields = [f for f in changed_fields if "." not in f]
    sub_by_top: Dict[str, List[str]] = {}
    for f in changed_fields:
        if "." in f:
            top, _, _rest = f.partition(".")
            sub_by_top.setdefault(top, []).append(f)
    deltas: List[Dict[str, Any]] = []
    for field in top_fields:
        entry: Dict[str, Any] = {
            "field": field,
            "before": pre_entity.get(field),
            "after": post_entity.get(field),
        }
        if field in sub_by_top:
            entry["changed_subfields"] = sorted(sub_by_top[field])
        deltas.append(entry)
    return deltas


def _state_ref(ir: Dict[str, Any], realized_count: int) -> Dict[str, Any]:
    src = ir.get("source") or {}
    ref = (src.get("dwg_path") or src.get("dwg_name")
           or src.get("original_path") or IR_SCHEMA_ID)
    state: Dict[str, Any] = {"kind": "ir", "ref": str(ref), "entity_count": realized_count}
    sha = src.get("sha256")
    if isinstance(sha, str) and sha:
        state["sha256"] = sha
    return state


def _deterministic_diff_id(pre_ir: Dict[str, Any], post_ir: Dict[str, Any],
                           comparison_basis: str = "handle",
                           diff_scope: Optional[str] = None,
                           tolerance_profile: Optional[Dict[str, Any]] = None) -> str:
    scope_key = diff_scope or ""

    if comparison_basis == "geometry":
        profile = tolerance_profile or default_tolerance_profile()
        payload_obj: Any = [
            "geometry",
            scope_key,
            _geometry_fingerprint_multiset(pre_ir, profile),
            _geometry_fingerprint_multiset(post_ir, profile),
        ]
    else:
        def sig(ir: Dict[str, Any]) -> List[Any]:
            by_handle, _ = index_entities_by_handle(ir)
            out: List[Any] = []
            for h in sorted(by_handle):
                e = by_handle[h]
                xdata = _canonical_xdata(e)
                out.append([
                    h,
                    e.get("dxf_name"),
                    e.get("layer"),
                    e.get("bbox"),
                    _canonical(e.get("geometry")),
                ] + ([xdata] if xdata else []))
            return out

        payload_obj = [comparison_basis, scope_key,
                       _canonical(sig(pre_ir)), _canonical(sig(post_ir))]

    payload = json.dumps(payload_obj, ensure_ascii=False, sort_keys=True, default=str)
    digest = hashlib.sha256(payload.encode("utf-8")).hexdigest()[:16]
    return "diff-%s" % digest


_ANGLE_KEYS = frozenset({"start_angle", "end_angle", "rotation"})
_SCALE_KEYS = frozenset({"scale", "bulge", "minor_ratio"})


def default_tolerance_profile(geometry_tolerance: float = DEFAULT_GEOMETRY_TOLERANCE
                              ) -> Dict[str, Any]:
    return {
        "length": geometry_tolerance,
        "angle": DEFAULT_ANGLE_TOLERANCE,
        "scale": DEFAULT_SCALE_TOLERANCE,
        "large_coordinate_threshold": LARGE_COORDINATE_THRESHOLD,
        "large_coordinate_relative_tolerance": LARGE_COORDINATE_RELATIVE_TOLERANCE,
    }


def _quantity_kind(key: Optional[str]) -> str:
    if key in _ANGLE_KEYS:
        return "angle"
    if key in _SCALE_KEYS:
        return "scale"
    return "length"


def _effective_tolerance(kind: str, value: float, profile: Dict[str, Any]) -> float:
    base = profile.get(kind, profile.get("length", DEFAULT_GEOMETRY_TOLERANCE))
    if kind != "length":
        return base
    threshold = profile.get("large_coordinate_threshold", LARGE_COORDINATE_THRESHOLD)
    rel_tol = profile.get("large_coordinate_relative_tolerance",
                          LARGE_COORDINATE_RELATIVE_TOLERANCE)
    magnitude = abs(value)
    if magnitude <= threshold:
        return base
    return max(base, magnitude * rel_tol)


def _length_leaf_extent(value: Any, kind: str = "length") -> float:
    if isinstance(value, bool):
        return 0.0
    if isinstance(value, (int, float)):
        return abs(float(value)) if kind == "length" else 0.0
    if isinstance(value, dict):
        return max((_length_leaf_extent(v, _quantity_kind(k)) for k, v in value.items()),
                  default=0.0)
    if isinstance(value, (list, tuple)):
        return max((_length_leaf_extent(v, kind) for v in value), default=0.0)
    return 0.0


def _drawing_length_extent(*irs: Dict[str, Any]) -> float:
    extent = 0.0
    for ir in irs:
        for e in ((ir or {}).get("entities") or []):
            if isinstance(e, dict):
                extent = max(extent, _length_leaf_extent(e.get("geometry")))
    return extent


def _resolve_tolerance_profile(profile: Dict[str, Any], *irs: Dict[str, Any]) -> Dict[str, Any]:
    resolved = dict(profile)
    extent = _drawing_length_extent(*irs)
    resolved["length"] = _effective_tolerance("length", extent, profile)
    resolved["large_coordinate_threshold"] = float("inf")
    return resolved


def _quantize(value: Any, profile: Dict[str, Any], kind: str = "length") -> Any:
    if isinstance(value, bool):
        return value
    if isinstance(value, (int, float)):
        tol = _effective_tolerance(kind, float(value), profile)
        if tol <= 0:
            return value
        return round(value / tol)
    if isinstance(value, dict):
        return {k: _quantize(v, profile, _quantity_kind(k)) for k, v in value.items()}
    if isinstance(value, (list, tuple)):
        return [_quantize(v, profile, kind) for v in value]
    return value


def _geometry_fingerprint(entity: Dict[str, Any], profile: Dict[str, Any]
                          ) -> Tuple[Any, Any, Any]:
    geom_key = _canonical(_quantize(entity.get("geometry"), profile))
    return (entity.get("dxf_name"), entity.get("layer"), geom_key)


def _geometry_fingerprint_multiset(ir: Dict[str, Any], profile: Dict[str, Any]) -> List[Any]:
    entities = [e for e in (ir.get("entities") or []) if isinstance(e, dict)]
    fps = [_canonical(_geometry_fingerprint(e, profile)) for e in entities]
    fps.sort(key=repr)
    return fps


def _exact_fingerprint(entity: Dict[str, Any]) -> Tuple[Any, Any, Any]:
    return (entity.get("dxf_name"), entity.get("layer"), _canonical(entity.get("geometry")))


def _bucket_by_exact_fingerprint(entities: List[Dict[str, Any]]
                                ) -> Dict[Tuple[Any, Any, Any], List[Dict[str, Any]]]:
    buckets: Dict[Tuple[Any, Any, Any], List[Dict[str, Any]]] = {}
    for ent in entities:
        if isinstance(ent, dict):
            buckets.setdefault(_exact_fingerprint(ent), []).append(ent)
    return buckets


def _by_handle_sort_key(ent: Dict[str, Any]) -> str:
    return ent.get("handle") or ""


def _geometry_within_tolerance(pre_geom: Any, post_geom: Any, profile: Dict[str, Any],
                               kind: str = "length") -> bool:
    if isinstance(pre_geom, bool) or isinstance(post_geom, bool):
        return pre_geom == post_geom
    if isinstance(pre_geom, (int, float)) and isinstance(post_geom, (int, float)):
        magnitude = max(abs(float(pre_geom)), abs(float(post_geom)))
        tol = _effective_tolerance(kind, magnitude, profile)
        return abs(float(pre_geom) - float(post_geom)) <= tol
    if isinstance(pre_geom, dict) and isinstance(post_geom, dict):
        if set(pre_geom.keys()) != set(post_geom.keys()):
            return False
        return all(_geometry_within_tolerance(pre_geom[k], post_geom[k], profile,
                                              _quantity_kind(k))
                  for k in pre_geom)
    if isinstance(pre_geom, (list, tuple)) and isinstance(post_geom, (list, tuple)):
        if len(pre_geom) != len(post_geom):
            return False
        return all(_geometry_within_tolerance(a, b, profile, kind)
                  for a, b in zip(pre_geom, post_geom))
    return pre_geom == post_geom


def _geometry_sketch(geometry: Any, profile: Dict[str, Any]) -> Tuple[int, float, float]:
    shape = numbers = 0
    at = reach = size = 0.0
    waiting = [(geometry, "length", 17)]
    while waiting:
        value, kind, path = waiting.pop()
        what: Any = value
        if isinstance(value, dict):
            what = len(value)
            waiting.extend((v, _quantity_kind(k), hash((path, k))) for k, v in value.items())
        elif isinstance(value, (list, tuple)):
            what = len(value)
            waiting.extend((v, kind, hash((path, i))) for i, v in enumerate(value))
        elif isinstance(value, (int, float)) and not isinstance(value, bool):
            weight = 1.0 + (path & 0xFFFFFFFF) / 0xFFFFFFFF
            at += weight * value
            size += abs(weight * value)
            reach += weight * _effective_tolerance(kind, float(value), profile)
            numbers += 1
            what = "number"
        shape += hash((path, what))
    return shape, at, reach + numbers * size * 1e-15


def _match_leftovers_within_tolerance(
        leftover_pre: List[Dict[str, Any]], leftover_post: List[Dict[str, Any]],
        profile: Dict[str, Any]
       ) -> Tuple[List[Dict[str, Any]], List[Dict[str, Any]], int]:
    def _type_layer(ent: Dict[str, Any]) -> Tuple[Any, Any]:
        return (ent.get("dxf_name"), ent.get("layer"))

    pre_groups: Dict[Tuple[Any, Any], List[Dict[str, Any]]] = {}
    for e in leftover_pre:
        pre_groups.setdefault(_type_layer(e), []).append(e)
    post_groups: Dict[Tuple[Any, Any], List[Dict[str, Any]]] = {}
    for e in leftover_post:
        post_groups.setdefault(_type_layer(e), []).append(e)

    still_pre: List[Dict[str, Any]] = []
    still_post: List[Dict[str, Any]] = []
    matched = 0

    for tl in sorted(set(pre_groups) | set(post_groups), key=lambda k: (k[0] or "", k[1] or "")):
        pre_list = sorted(pre_groups.get(tl, []), key=_by_handle_sort_key)
        post_list = sorted(post_groups.get(tl, []), key=_by_handle_sort_key)
        used_post = [False] * len(post_list)
        places = sorted((*_geometry_sketch(post_e.get("geometry"), profile)[:2], j)
                        for j, post_e in enumerate(post_list))
        for pre_e in pre_list:
            shape, at, reach = _geometry_sketch(pre_e.get("geometry"), profile)
            near = [j for _, _, j in places[bisect_left(places, (shape, at - reach)):
                                            bisect_right(places, (shape, at + reach, len(post_list)))]
                    if not used_post[j]]
            heapify(near)
            match_idx = None
            while near and match_idx is None:
                j = heappop(near)
                if _geometry_within_tolerance(pre_e.get("geometry"), post_list[j].get("geometry"),
                                              profile):
                    match_idx = j
            if match_idx is None:
                still_pre.append(pre_e)
            else:
                used_post[match_idx] = True
                matched += 1
        still_post.extend(post_e for j, post_e in enumerate(post_list) if not used_post[j])

    return still_pre, still_post, matched


def _shape_only(value: Any) -> Any:
    if isinstance(value, dict):
        return {k: _shape_only(v) for k, v in value.items() if not k.endswith(("_handle", "_handles"))}
    if isinstance(value, list):
        return [_shape_only(v) for v in value]
    return value


def _entities_by_shape(ir: Dict[str, Any]) -> List[Dict[str, Any]]:
    return [{**e, "geometry": _shape_only(e.get("geometry"))} for e in (ir.get("entities") or []) if isinstance(e, dict)]


def _compute_diff_geometry_basis(pre_ir: Dict[str, Any], post_ir: Dict[str, Any],
                                 tolerance_profile: Dict[str, Any],
                                 diff_scope: Optional[str] = None) -> Dict[str, Any]:
    pre_ir = pre_ir or {}
    post_ir = post_ir or {}
    profile = _resolve_tolerance_profile(tolerance_profile, pre_ir, post_ir)

    pre_entities = _entities_by_shape(pre_ir)
    post_entities = _entities_by_shape(post_ir)

    pre_fp = _bucket_by_exact_fingerprint(pre_entities)
    post_fp = _bucket_by_exact_fingerprint(post_entities)

    unchanged_count = 0
    leftover_pre: List[Dict[str, Any]] = []
    leftover_post: List[Dict[str, Any]] = []
    for fp in sorted(set(pre_fp) | set(post_fp), key=repr):
        pre_list = sorted(pre_fp.get(fp, []), key=_by_handle_sort_key)
        post_list = sorted(post_fp.get(fp, []), key=_by_handle_sort_key)
        n = min(len(pre_list), len(post_list))
        unchanged_count += n
        leftover_pre.extend(pre_list[n:])
        leftover_post.extend(post_list[n:])

    leftover_pre, leftover_post, tol_matched = _match_leftovers_within_tolerance(
        leftover_pre, leftover_post, profile)
    unchanged_count += tol_matched

    def _type_layer(ent: Dict[str, Any]) -> Tuple[Any, Any]:
        return (ent.get("dxf_name"), ent.get("layer"))

    pre_tl: Dict[Tuple[Any, Any], List[Dict[str, Any]]] = {}
    for e in leftover_pre:
        pre_tl.setdefault(_type_layer(e), []).append(e)
    post_tl: Dict[Tuple[Any, Any], List[Dict[str, Any]]] = {}
    for e in leftover_post:
        post_tl.setdefault(_type_layer(e), []).append(e)

    changed_handles: List[Dict[str, Any]] = []
    by_type: Dict[str, Dict[str, int]] = {}
    layer_changes: List[Dict[str, Any]] = []
    geometry_changes: List[Dict[str, Any]] = []
    bbox_changes: List[Dict[str, Any]] = []
    modified_count = 0
    added_entities: List[Dict[str, Any]] = []
    removed_entities: List[Dict[str, Any]] = []

    def _bump(dxf: str, kind: str) -> None:
        slot = by_type.setdefault(dxf or "", {"added": 0, "removed": 0, "modified": 0})
        slot[kind] += 1

    for tl in sorted(set(pre_tl) | set(post_tl), key=lambda k: (k[0] or "", k[1] or "")):
        pre_list = sorted(pre_tl.get(tl, []), key=_by_handle_sort_key)
        post_list = sorted(post_tl.get(tl, []), key=_by_handle_sort_key)
        n = min(len(pre_list), len(post_list))
        for pre_e, post_e in zip(pre_list[:n], post_list[:n]):
            fields = [f for f in classify_change(pre_e, post_e) if f != "xdata"]
            if not fields:
                unchanged_count += 1
                continue
            modified_count += 1
            dxf = post_e.get("dxf_name", pre_e.get("dxf_name", "")) or ""
            handle = post_e.get("handle") or pre_e.get("handle") or ""
            rec: Dict[str, Any] = {
                "handle": handle,
                "change": "modified",
                "fields": _field_delta(pre_e, post_e, fields),
            }
            if dxf:
                rec["dxf_name"] = dxf
            post_layer = post_e.get("layer")
            if isinstance(post_layer, str):
                rec["layer"] = post_layer
            changed_handles.append(rec)
            _bump(dxf, "modified")

            if "layer" in fields:
                layer_changes.append({
                    "handle": handle, "dxf_name": dxf,
                    "before": pre_e.get("layer"), "after": post_e.get("layer"),
                })
            if "geometry" in fields:
                geometry_changes.append({
                    "handle": handle, "dxf_name": dxf,
                    "changed_keys": [f for f in fields if f.startswith("geometry.")],
                })
            if "bbox" in fields:
                bbox_changes.append({
                    "handle": handle, "dxf_name": dxf,
                    "before": pre_e.get("bbox"), "after": post_e.get("bbox"),
                })
        added_entities.extend(post_list[n:])
        removed_entities.extend(pre_list[n:])

    for ent in sorted(added_entities, key=_by_handle_sort_key):
        dxf = ent.get("dxf_name", "") or ""
        rec = {"handle": ent.get("handle") or "", "change": "added"}
        if dxf:
            rec["dxf_name"] = dxf
        layer = ent.get("layer")
        if isinstance(layer, str):
            rec["layer"] = layer
        changed_handles.append(rec)
        _bump(dxf, "added")

    for ent in sorted(removed_entities, key=_by_handle_sort_key):
        dxf = ent.get("dxf_name", "") or ""
        rec = {"handle": ent.get("handle") or "", "change": "removed"}
        if dxf:
            rec["dxf_name"] = dxf
        layer = ent.get("layer")
        if isinstance(layer, str):
            rec["layer"] = layer
        changed_handles.append(rec)
        _bump(dxf, "removed")

    _kind_order = {"added": 0, "removed": 1, "modified": 2}
    changed_handles.sort(key=lambda r: (_kind_order.get(r["change"], 9), r["handle"]))

    added_count = len(added_entities)
    deleted_count = len(removed_entities)
    entity_count_before = len(pre_entities)
    entity_count_after = len(post_entities)

    summary: Dict[str, Any] = {
        "added": added_count,
        "removed": deleted_count,
        "modified": modified_count,
        "unchanged": unchanged_count,
        "entity_count_before": entity_count_before,
        "entity_count_after": entity_count_after,
        "by_type": by_type,
        "created_count": added_count,
        "deleted_count": deleted_count,
        "modified_count": modified_count,
        "unchanged_count": unchanged_count,
    }

    warnings: List[str] = []
    if pre_ir.get("schema") != IR_SCHEMA_ID:
        warnings.append("before IR schema is %r (expected %s)"
                        % (pre_ir.get("schema"), IR_SCHEMA_ID))
    if post_ir.get("schema") != IR_SCHEMA_ID:
        warnings.append("after IR schema is %r (expected %s)"
                        % (post_ir.get("schema"), IR_SCHEMA_ID))

    diagnostics: Dict[str, Any] = {
        "comparison_basis": "geometry",
        "geometry_tolerance": tolerance_profile.get("length"),
        "tolerance_profile": dict(tolerance_profile),
        "warnings": warnings,
        "errors": [],
        "pre_coverage_level": pre_ir.get("coverage_level"),
        "post_coverage_level": post_ir.get("coverage_level"),
    }

    return {
        "schema": DIFF_SCHEMA_ID,
        "diff_id": _deterministic_diff_id(pre_ir, post_ir, comparison_basis="geometry",
                                          diff_scope=diff_scope, tolerance_profile=profile),
        "before_ref": _state_ref(pre_ir, entity_count_before),
        "after_ref": _state_ref(post_ir, entity_count_after),
        "changed_handles": changed_handles,
        "summary": summary,
        "diagnostics": diagnostics,
        "layer_changes": layer_changes,
        "geometry_changes": geometry_changes,
        "bbox_changes": bbox_changes,
    }


def compute_diff(pre_ir: Dict[str, Any], post_ir: Dict[str, Any],
                 comparison_basis: str = "handle",
                 geometry_tolerance: float = DEFAULT_GEOMETRY_TOLERANCE,
                 diff_scope: Optional[str] = None,
                 seed_baseline_mask: Optional[List[Dict[str, Any]]] = None,
                 tolerance_profile: Optional[Dict[str, Any]] = None) -> Dict[str, Any]:
    resolved_scope = _resolve_diff_scope(diff_scope)
    profile = (tolerance_profile if tolerance_profile is not None
              else default_tolerance_profile(geometry_tolerance))

    pre_ir, pre_excluded = _apply_diff_scope(pre_ir or {}, resolved_scope,
                                             seed_baseline_mask, profile)
    post_ir, post_excluded = _apply_diff_scope(post_ir or {}, resolved_scope,
                                               seed_baseline_mask, profile)

    if comparison_basis == "geometry":
        diff = _compute_diff_geometry_basis(pre_ir, post_ir, profile, resolved_scope)
        diff["diagnostics"]["diff_scope"] = resolved_scope
        diff["diagnostics"]["scope_excluded_before"] = pre_excluded
        diff["diagnostics"]["scope_excluded_after"] = post_excluded
        if resolved_scope == FULL_DATABASE:
            diff["diagnostics"]["seed_baseline_excluded_before"] = pre_excluded
            diff["diagnostics"]["seed_baseline_excluded_after"] = post_excluded
        return diff

    pre_by_handle, pre_problems = index_entities_by_handle(pre_ir)
    post_by_handle, post_problems = index_entities_by_handle(post_ir)

    pre_handles = set(pre_by_handle)
    post_handles = set(post_by_handle)

    created = sorted(post_handles - pre_handles)
    deleted = sorted(pre_handles - post_handles)
    common = sorted(pre_handles & post_handles)

    changed_handles: List[Dict[str, Any]] = []

    by_type: Dict[str, Dict[str, int]] = {}

    def _bump(dxf: str, kind: str) -> None:
        slot = by_type.setdefault(dxf or "", {"added": 0, "removed": 0, "modified": 0})
        slot[kind] += 1

    for h in created:
        ent = post_by_handle[h]
        dxf = ent.get("dxf_name", "") or ""
        rec: Dict[str, Any] = {"handle": h, "change": "added"}
        if dxf:
            rec["dxf_name"] = dxf
        layer = ent.get("layer")
        if isinstance(layer, str):
            rec["layer"] = layer
        changed_handles.append(rec)
        _bump(dxf, "added")

    for h in deleted:
        ent = pre_by_handle[h]
        dxf = ent.get("dxf_name", "") or ""
        rec = {"handle": h, "change": "removed"}
        if dxf:
            rec["dxf_name"] = dxf
        layer = ent.get("layer")
        if isinstance(layer, str):
            rec["layer"] = layer
        changed_handles.append(rec)
        _bump(dxf, "removed")

    modified_handles: List[str] = []
    unchanged_count = 0
    layer_changes: List[Dict[str, Any]] = []
    geometry_changes: List[Dict[str, Any]] = []
    bbox_changes: List[Dict[str, Any]] = []

    for h in common:
        pre_e = pre_by_handle[h]
        post_e = post_by_handle[h]
        fields = classify_change(pre_e, post_e)
        if not fields:
            unchanged_count += 1
            continue
        modified_handles.append(h)
        dxf = post_e.get("dxf_name", pre_e.get("dxf_name", "")) or ""
        rec = {
            "handle": h,
            "change": "modified",
            "fields": _field_delta(pre_e, post_e, fields),
        }
        if dxf:
            rec["dxf_name"] = dxf
        post_layer = post_e.get("layer")
        if isinstance(post_layer, str):
            rec["layer"] = post_layer
        changed_handles.append(rec)
        _bump(dxf, "modified")

        if "layer" in fields:
            layer_changes.append({
                "handle": h, "dxf_name": dxf,
                "before": pre_e.get("layer"), "after": post_e.get("layer"),
            })
        if "geometry" in fields:
            geometry_changes.append({
                "handle": h, "dxf_name": dxf,
                "changed_keys": [f for f in fields if f.startswith("geometry.")],
            })
        if "bbox" in fields:
            bbox_changes.append({
                "handle": h, "dxf_name": dxf,
                "before": pre_e.get("bbox"), "after": post_e.get("bbox"),
            })

    _kind_order = {"added": 0, "removed": 1, "modified": 2}
    changed_handles.sort(key=lambda r: (_kind_order.get(r["change"], 9), r["handle"]))

    added_count = len(created)
    deleted_count = len(deleted)
    modified_count = len(modified_handles)
    entity_count_before = len(pre_handles)
    entity_count_after = len(post_handles)

    summary: Dict[str, Any] = {
        "added": added_count,
        "removed": deleted_count,
        "modified": modified_count,
        "unchanged": unchanged_count,
        "entity_count_before": entity_count_before,
        "entity_count_after": entity_count_after,
        "by_type": by_type,
        "created_count": added_count,
        "deleted_count": deleted_count,
        "modified_count": modified_count,
        "unchanged_count": unchanged_count,
    }

    warnings: List[str] = []
    errors: List[str] = []
    for label, probs in (("before", pre_problems), ("after", post_problems)):
        for p in probs:
            warnings.append("%s IR: %s" % (label, p))
    if pre_ir.get("schema") != IR_SCHEMA_ID:
        warnings.append("before IR schema is %r (expected %s)"
                        % (pre_ir.get("schema"), IR_SCHEMA_ID))
    if post_ir.get("schema") != IR_SCHEMA_ID:
        warnings.append("after IR schema is %r (expected %s)"
                        % (post_ir.get("schema"), IR_SCHEMA_ID))

    diagnostics: Dict[str, Any] = {
        "comparison_basis": "handle",
        "warnings": warnings,
        "errors": errors,
        "unjoinable_before": len(pre_problems),
        "unjoinable_after": len(post_problems),
        "pre_coverage_level": pre_ir.get("coverage_level"),
        "post_coverage_level": post_ir.get("coverage_level"),
    }

    diff: Dict[str, Any] = {
        "schema": DIFF_SCHEMA_ID,
        "diff_id": _deterministic_diff_id(pre_ir, post_ir, comparison_basis=comparison_basis,
                                          diff_scope=resolved_scope),
        "before_ref": _state_ref(pre_ir, entity_count_before),
        "after_ref": _state_ref(post_ir, entity_count_after),
        "changed_handles": changed_handles,
        "summary": summary,
        "diagnostics": diagnostics,
        "layer_changes": layer_changes,
        "geometry_changes": geometry_changes,
        "bbox_changes": bbox_changes,
    }
    diff["diagnostics"]["diff_scope"] = resolved_scope
    diff["diagnostics"]["scope_excluded_before"] = pre_excluded
    diff["diagnostics"]["scope_excluded_after"] = post_excluded
    if resolved_scope == FULL_DATABASE:
        diff["diagnostics"]["seed_baseline_excluded_before"] = pre_excluded
        diff["diagnostics"]["seed_baseline_excluded_after"] = post_excluded
    return diff


def _mutated_fixture(base_ir: Dict[str, Any]) -> Dict[str, Any]:
    post = json.loads(json.dumps(base_ir))
    ents = post.get("entities") or []

    for e in ents:
        if e.get("handle") == "2A7" and e.get("dxf_name") == "LINE":
            e["layer"] = "DEMO_MOVED"
            geom = e.setdefault("geometry", {"kind": "line"})
            geom["end"] = [20.0, 5.0, 0.0]
            e["bbox"] = [0.0, 0.0, 0.0, 20.0, 5.0, 0.0]
            break

    new_ent = {
        "handle": "2FF",
        "class": "AcDbCircle",
        "dxf_name": "CIRCLE",
        "owner_handle": ents[0].get("owner_handle", "") if ents else "",
        "space": "model",
        "layer": "NEWLAYER",
        "bbox": [98.0, 98.0, 0.0, 102.0, 102.0, 0.0],
        "geometry": {"kind": "circle", "center": [100.0, 100.0, 0.0], "radius": 2.0},
        "source": {"extractor": "cad_diff.selfdemo", "decoded": True},
    }
    ents.append(new_ent)
    post["entities"] = ents

    diag = post.setdefault("diagnostics", {})
    diag["entity_count"] = len(ents)
    diag["realized_entity_count"] = len(ents)
    by_type: Dict[str, int] = {}
    for e in ents:
        dxf = e.get("dxf_name", "") or ""
        by_type[dxf] = by_type.get(dxf, 0) + 1
    diag["entities_by_type"] = by_type
    return post


def _selftest() -> int:
    ir_builder = _import_optional("ir_builder")
    if ir_builder is None or not hasattr(ir_builder, "make_fixture_ir"):
        print("== cad_diff self-demo ==")
        print("ir_builder.make_fixture_ir unavailable -> NOT_IMPLEMENTED (no fake PASS)")
        return 2

    pre = ir_builder.make_fixture_ir()
    post = _mutated_fixture(pre)

    diff = compute_diff(pre, post)

    by_handle_change = {(r["handle"], r["change"]): r for r in diff["changed_handles"]}
    added_rec = by_handle_change.get(("2FF", "added"))
    modified_rec = by_handle_change.get(("2A7", "modified"))

    summary = diff["summary"]

    print("== cad_diff self-demo ==")
    print("schema                 : %s" % diff["schema"])
    print("diff_id                : %s" % diff["diff_id"])
    print("before entities        : %s" % diff["before_ref"].get("entity_count"))
    print("after  entities        : %s" % diff["after_ref"].get("entity_count"))
    print("summary added/removed/modified/unchanged : %d/%d/%d/%d"
          % (summary["added"], summary["removed"], summary["modified"],
             summary["unchanged"]))
    print("summary created/deleted/modified (alias) : %d/%d/%d"
          % (summary["created_count"], summary["deleted_count"],
             summary["modified_count"]))
    print("by_type                : %s" % json.dumps(summary["by_type"],
                                                     ensure_ascii=False, sort_keys=True))
    print("added handle 2FF       : %s" % ("present" if added_rec else "MISSING"))
    if modified_rec:
        fields = [f["field"] for f in modified_rec.get("fields", [])]
        print("modified handle 2A7    : fields=%s" % sorted(fields))
    print("layer_changes          : %s" % json.dumps(diff["layer_changes"],
                                                     ensure_ascii=False))
    print("geometry_changes       : %s" % json.dumps(diff["geometry_changes"],
                                                     ensure_ascii=False))
    print("diagnostics.basis      : %s" % diff["diagnostics"]["comparison_basis"])

    diff2 = compute_diff(pre, post)
    deterministic = (json.dumps(diff, sort_keys=True, ensure_ascii=False)
                     == json.dumps(diff2, sort_keys=True, ensure_ascii=False))
    print("determinism (re-run)   : %s" % deterministic)

    added_ok = added_rec is not None and added_rec["change"] == "added"
    modified_fields = ([f["field"] for f in modified_rec["fields"]]
                       if modified_rec else [])
    modified_ok = (modified_rec is not None
                   and modified_rec["change"] == "modified"
                   and "layer" in modified_fields
                   and "geometry" in modified_fields)
    counts_ok = (summary["added"] == 1 and summary["removed"] == 0
                 and summary["modified"] == 1
                 and summary["created_count"] == 1
                 and summary["deleted_count"] == 0
                 and summary["unchanged_count"] == summary["unchanged"])
    unchanged_ok = summary["unchanged"] == 2
    schema_ok = diff["schema"] == DIFF_SCHEMA_ID
    basis_ok = diff["diagnostics"]["comparison_basis"] == "handle"
    line_pre = next(e for e in pre["entities"] if e["handle"] == "2A7")
    line_post = next(e for e in post["entities"] if e["handle"] == "2A7")
    classify_fields = classify_change(line_pre, line_post)
    classify_ok = ("layer" in classify_fields and "geometry" in classify_fields
                   and "geometry.end" in classify_fields)
    self_diff = compute_diff(pre, pre)
    self_ok = (self_diff["summary"]["added"] == 0
               and self_diff["summary"]["removed"] == 0
               and self_diff["summary"]["modified"] == 0
               and self_diff["summary"]["unchanged"] == len(pre["entities"]))

    print("added_ok=%s modified_ok=%s counts_ok=%s unchanged_ok=%s "
          "schema_ok=%s basis_ok=%s classify_ok=%s self_ok=%s deterministic=%s"
          % (added_ok, modified_ok, counts_ok, unchanged_ok, schema_ok,
             basis_ok, classify_ok, self_ok, deterministic))

    passed = all([added_ok, modified_ok, counts_ok, unchanged_ok, schema_ok,
                  basis_ok, classify_ok, self_ok, deterministic])
    print("RESULT                 : %s" % ("PASS" if passed else "FAIL"))
    return 0 if passed else 1


if __name__ == "__main__":
    sys.exit(_selftest())
