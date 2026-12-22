#!/usr/bin/env python
"""Lane B3 — DWG Graph IR builder (CAD OS Layer, Phase 2).

Normalize a ``dwg_geometry_extract.v1`` payload (the output of the
``dwg_truth_autocad`` router route: a flat list of entities shaped
``{handle, object_id, type, layer, geometry}`` plus ``summary.modelspace_count``)
into the engine-neutral ``ariadne.dwg_graph_ir.v1`` graph IR
(see schemas/dwg_graph_ir.v1.schema.json).

Stdlib only (Python 3.12). The catalog/config JSON on this box is BOM-prefixed,
so any JSON read here uses ``encoding="utf-8-sig"``.

Public API (INTERFACE CONTRACT):
    build_ir_from_extract(extract: dict, summary: dict | None, source_meta: dict) -> dict
    load_ir(path) -> dict
    write_ir(ir, path, *, enforce_schema=True) -> str   # hard conformance gate (F-C1-1)
    validate_ir(ir) -> (ok, method, errors)             # reusable conformance battery
    assert_ir_conforms(ir) -> True | raises IRConformanceError
    make_fixture_ir() -> dict          # small valid golden IR for skeleton/tests

The truth gate is ``diagnostics.entity_count == len(ir["entities"])``; cross-checking
against ``summary.modelspace_count`` produces ``diagnostics.coverage`` + warnings.
This module never fakes success: a count mismatch is recorded as a warning and
``coverage.match == False``, not silently smoothed over.
"""
from __future__ import annotations

import hashlib
import json
import math
from pathlib import Path

try:
    from full_roundtrip_capstone import VPORT_MANAGED_FIELDS
except Exception:  # pragma: no cover - local fallback keeps the builder standalone
    VPORT_MANAGED_FIELDS = ("center", "height", "width")

IR_SCHEMA_ID = "ariadne.dwg_graph_ir.v1"
IR_PRODUCER_VERSION = "1.1.0"
E212_NATIVE_SCENE_PROFILE = "ariadne.dwg_graph_ir.e212_native_scene_v2"
STABLE_ID_FLOAT_EPSILON = 1e-6

_STABLE_ID_EXCLUDED_ENTITY_FIELDS = frozenset((
    "bbox",
    "block_record_handle",
    # color_index/color_method/true_color, linetype/lineweight, and xclip are
    # volatile DISPLAY attributes (PR #29 emission): kept in the output entity for
    # faithful rendering, but a recolor / re-linetype / re-clip must diff as a
    # MODIFY of the same entity (not delete+create), so they are excluded from
    # stable identity. Also keeps stable_ids drift-free vs pre-#29 IRs.
    "color_index",
    "color_method",
    "dim_block_handle",
    "dim_block_name",
    "extension_dictionary_handle",
    "handle",
    "leader_length",
    "linetype",
    "lineweight",
    "object_id",
    "origin",
    "owner_handle",
    "reactors",
    "source",
    "spline_control_points",
    "spline_knots",
    "stable_id",
    "stable_id_ordinal",
    "true_color",
    "xclip",
    "xdata",
))
_STABLE_ID_VIEWPORT_GEOMETRY_EXCLUDES = frozenset(VPORT_MANAGED_FIELDS)
_STABLE_ID_NESTED_HANDLE_KEYS = frozenset(("handle",))
_STABLE_ID_GEOMETRY_HANDLE_KEYS = frozenset((
    "block_record_handle", "dynamic_evaluated_btr_handle",
))

# dwg_geometry_extract geometry.kind -> IR geometry.kind. The extract contract
# uses a narrower kind set; map straight through and fall back to "unsupported"
# for anything the extractor flagged as undecoded (no-fake-success).
_EXTRACT_KIND_TO_IR_KIND = {
    "line": "line",
    "polyline": "polyline",
    "lwpolyline": "lwpolyline",
    "arc": "arc",
    "circle": "circle",
    "ellipse": "ellipse",
    "spline": "spline",
    "point": "point",
    "text": "text",
    "mtext": "mtext",
    "block_reference": "block_reference",
    "attribute": "attribute",
    "dimension": "dimension",
    "leader": "leader",
    "hatch": "hatch",
    "solid": "solid",
    "region": "region",
    "viewport": "viewport",
    "ray": "ray",
    "xline": "xline",
    "proxy": "proxy",
    "unsupported": "unsupported",
}

# DXF type name -> runtime (AcDb*) class name, best-effort. Only used to populate
# entity.class when the extract did not carry a runtime_type. Unknown types get a
# generic "AcDbEntity" so the required field is always a non-empty string.
_DXF_TO_RUNTIME_CLASS = {
    "LINE": "AcDbLine",
    "LWPOLYLINE": "AcDbPolyline",
    "POLYLINE": "AcDb2dPolyline",
    "ARC": "AcDbArc",
    "CIRCLE": "AcDbCircle",
    "ELLIPSE": "AcDbEllipse",
    "SPLINE": "AcDbSpline",
    "POINT": "AcDbPoint",
    "TEXT": "AcDbText",
    "MTEXT": "AcDbMText",
    "INSERT": "AcDbBlockReference",
    "ATTRIB": "AcDbAttribute",
    "ATTDEF": "AcDbAttributeDefinition",
    "DIMENSION": "AcDbDimension",
    "LEADER": "AcDbLeader",
    "MLEADER": "AcDbMLeader",
    "HATCH": "AcDbHatch",
    "SOLID": "AcDbTrace",
    "3DSOLID": "AcDb3dSolid",
    "REGION": "AcDbRegion",
    "VIEWPORT": "AcDbViewport",
    "RAY": "AcDbRay",
    "XLINE": "AcDbXline",
}


# --- point / bbox normalization ------------------------------------------------

def _to_number(v):
    """Coerce a scalar to float, returning None when not numeric."""
    if isinstance(v, bool):  # bool is an int subclass; never a coordinate
        return None
    if isinstance(v, (int, float)):
        return float(v)
    if isinstance(v, str):
        try:
            return float(v)
        except (TypeError, ValueError):
            return None
    return None


def _strict_native_profile_number(value):
    """Normalize a real JSON number without accepting numeric strings/bools."""
    if isinstance(value, bool) or not isinstance(value, (int, float)):
        return None
    number = float(value)
    return number if math.isfinite(number) else None


def _strict_native_profile_point3(value):
    """Normalize an E212 point/vector only when all three JSON values are numeric."""
    if not isinstance(value, (list, tuple)) or len(value) != 3:
        return None
    point = [_strict_native_profile_number(component) for component in value]
    if any(component is None for component in point):
        return None
    return point


def _as_point3(p):
    """Normalize a point from any extract form into IR [x, y, z] (point3).

    Accepts dict {x,y,z} / {X,Y,Z}, list/tuple [x,y(,z)], or None.
    Missing z defaults to 0.0. Returns None when no usable point is present.
    """
    if p is None:
        return None
    if isinstance(p, dict):
        x = _to_number(p.get("x", p.get("X")))
        y = _to_number(p.get("y", p.get("Y")))
        z = _to_number(p.get("z", p.get("Z")))
        if x is None and y is None and z is None:
            return None
        return [x or 0.0, y or 0.0, z or 0.0]
    if isinstance(p, (list, tuple)):
        nums = [_to_number(c) for c in p]
        nums = [n for n in nums if n is not None]
        if not nums:
            return None
        while len(nums) < 3:
            nums.append(0.0)
        return [nums[0], nums[1], nums[2]]
    return None


def _as_point2(p):
    """Normalize a point into IR [x, y] (point2). Accepts dict {x,y(,z)} /
    {X,Y(,Z)} or list/tuple; a z component is dropped. Returns None when no
    usable x/y is present. Used for the schema's point2 fields (viewport center,
    layout limits) so a native {x,y} object becomes the required 2-element array
    -- _as_point3 would wrongly pad it to 3 elements and still fail point2."""
    if p is None:
        return None
    if isinstance(p, dict):
        x = _to_number(p.get("x", p.get("X")))
        y = _to_number(p.get("y", p.get("Y")))
        if x is None and y is None:
            return None
        return [x or 0.0, y or 0.0]
    if isinstance(p, (list, tuple)):
        nums = [_to_number(c) for c in p]
        nums = [n for n in nums if n is not None]
        if len(nums) < 2:
            return None
        return [nums[0], nums[1]]
    return None


def _vertex_point(v):
    """Extract a point3 from one polyline vertex (dict, point-dict, or list)."""
    if isinstance(v, dict):
        if "point" in v:
            return _as_point3(v.get("point"))
        # vertex may itself be the point dict {x,y,z}
        pt = _as_point3(v)
        if pt is not None:
            return pt
        return None
    return _as_point3(v)


def _iter_geometry_points(geom):
    """Yield every point3 referenced by a geometry payload (for bbox compute)."""
    if not isinstance(geom, dict):
        return
    for key in ("start", "end", "center", "position"):
        pt = _as_point3(geom.get(key))
        if pt is not None:
            yield pt
    for v in geom.get("vertices") or []:
        pt = _vertex_point(v)
        if pt is not None:
            yield pt
    for cp in geom.get("control_points") or []:
        pt = _as_point3(cp)
        if pt is not None:
            yield pt


def _normalize_bbox(raw_bbox, geom):
    """Return an IR bbox [minX,minY,minZ,maxX,maxY,maxZ], or [] if none.

    Priority: an explicit bbox carried on the extract entity (dict {min,max}
    or {x_min,...} or a 6-list); otherwise compute the AABB from geometry points.
    A circle/arc carrying center+radius expands the box by the radius.
    """
    box = _bbox_from_explicit(raw_bbox)
    if box is not None:
        return box

    pts = list(_iter_geometry_points(geom))

    # circle / arc: grow the AABB to the radius around the center.
    if isinstance(geom, dict):
        center = _as_point3(geom.get("center"))
        radius = _to_number(geom.get("radius"))
        if center is not None and radius is not None and radius >= 0:
            cx, cy, cz = center
            return [cx - radius, cy - radius, cz, cx + radius, cy + radius, cz]

    if not pts:
        return []
    xs = [p[0] for p in pts]
    ys = [p[1] for p in pts]
    zs = [p[2] for p in pts]
    return [min(xs), min(ys), min(zs), max(xs), max(ys), max(zs)]


def _bbox_from_explicit(raw_bbox):
    """Parse an explicit bbox the extractor may have attached. None if unusable."""
    if raw_bbox is None:
        return None
    if isinstance(raw_bbox, (list, tuple)):
        nums = [_to_number(c) for c in raw_bbox]
        if len(nums) == 6 and all(n is not None for n in nums):
            return [float(n) for n in nums]
        if len(nums) == 4 and all(n is not None for n in nums):
            # [minX,minY,maxX,maxY] -> add z=0 plane
            return [nums[0], nums[1], 0.0, nums[2], nums[3], 0.0]
        return None
    if isinstance(raw_bbox, dict):
        mn = _as_point3(raw_bbox.get("min"))
        mx = _as_point3(raw_bbox.get("max"))
        if mn is not None and mx is not None:
            return [mn[0], mn[1], mn[2], mx[0], mx[1], mx[2]]
        # flat keyed form
        x0 = _to_number(raw_bbox.get("x_min", raw_bbox.get("min_x")))
        y0 = _to_number(raw_bbox.get("y_min", raw_bbox.get("min_y")))
        z0 = _to_number(raw_bbox.get("z_min", raw_bbox.get("min_z")))
        x1 = _to_number(raw_bbox.get("x_max", raw_bbox.get("max_x")))
        y1 = _to_number(raw_bbox.get("y_max", raw_bbox.get("max_y")))
        z1 = _to_number(raw_bbox.get("z_max", raw_bbox.get("max_z")))
        if None not in (x0, y0, x1, y1):
            return [x0, y0, z0 or 0.0, x1, y1, z1 or 0.0]
        return None
    return None


# --- rich-section point coercion (F-C1-1 fix) ----------------------------------

# Keys whose VALUES are schema-typed points inside the native rich sections
# (database, symbol_tables.viewports, block_table_records, block_definition
# headers) that build_ir_from_database_graph carries straight from the native
# result. The native ObjectARX side may emit these as {x,y(,z)} objects; the
# straight-through passthrough bypasses the per-entity _as_point3 normalization,
# so a viewport/extents point object survives un-normalized and violates the
# point2/point3 array shape dwg_graph_ir.v1 requires (F-C1-1 defect A: the
# measured failures were symbol_tables.viewports[].center + .view_direction).
_RICH_POINT3_KEYS = ("view_target", "view_direction", "target", "origin")
_RICH_POINT2_KEYS = ("center", "lower_left", "upper_right")


def _coerce_point3_key(d, key):
    """If d[key] is an object-form point, replace it with an IR point3 array."""
    if isinstance(d, dict) and isinstance(d.get(key), dict):
        pt = _as_point3(d[key])
        if pt is not None:
            d[key] = pt


def _coerce_point2_key(d, key):
    """If d[key] is an object-form point, replace it with an IR point2 array."""
    if isinstance(d, dict) and isinstance(d.get(key), dict):
        pt = _as_point2(d[key])
        if pt is not None:
            d[key] = pt


def _coerce_rich_section_points(ir):
    """Normalize object-form points ({x,y(,z)}) to IR arrays in the rich IR
    sections that build_ir_from_database_graph carries straight from the native
    result. Surgical + idempotent: only object values under a known schema-point
    key are converted; arrays, database.header_vars (raw sysvar passthrough), and
    the entities[] list are left untouched. Fixes F-C1-1 defect A without
    reshaping anything the schema does not type as a point."""
    db = ir.get("database")
    if isinstance(db, dict):
        _coerce_point3_key(db, "insbase")
        ext = db.get("extents")
        if isinstance(ext, dict):
            _coerce_point3_key(ext, "extmin")
            _coerce_point3_key(ext, "extmax")
            _coerce_point2_key(ext, "limmin")
            _coerce_point2_key(ext, "limmax")
    st = ir.get("symbol_tables")
    if isinstance(st, dict):
        for vp in st.get("viewports") or []:
            for k in _RICH_POINT2_KEYS:
                _coerce_point2_key(vp, k)
            for k in _RICH_POINT3_KEYS:
                _coerce_point3_key(vp, k)
        for btr in st.get("block_table_records") or []:
            _coerce_point3_key(btr, "origin")
    for bd in ir.get("block_definitions") or []:
        _coerce_point3_key(bd, "origin")
    return ir


# --- geometry normalization ----------------------------------------------------

def _normalize_geometry(raw_geom):
    """Normalize an extract geometry payload into an IR geometry dict.

    Always returns a dict with a valid ``kind``. Point-bearing fields are
    converted to point3 arrays; vertices are normalized to {point,...}.
    additionalProperties is open in the IR, so unknown extras pass through.
    """
    if not isinstance(raw_geom, dict):
        return {"kind": "unsupported"}

    raw_kind = raw_geom.get("kind")
    kind = _EXTRACT_KIND_TO_IR_KIND.get(
        raw_kind.lower() if isinstance(raw_kind, str) else raw_kind,
        "unsupported",
    )

    geom: dict = {"kind": kind}

    # pass through unknown/extra fields verbatim (richer engines attach extras)
    for k, v in raw_geom.items():
        if k in ("kind", "start", "end", "center", "position", "base_point",
                 "unit_dir", "alignment_point", "vertices", "control_points",
                 "normal", "major_axis", "scale"):
            continue
        geom[k] = v

    for key in ("start", "end", "center", "position", "base_point", "unit_dir",
                "alignment_point", "normal", "major_axis", "scale"):
        pt = _as_point3(raw_geom.get(key))
        if pt is not None:
            geom[key] = pt

    verts = raw_geom.get("vertices")
    if isinstance(verts, list) and verts:
        norm_verts = []
        for v in verts:
            pt = _vertex_point(v)
            entry: dict = {}
            if pt is not None:
                entry["point"] = pt
            if isinstance(v, dict):
                for vk in ("bulge", "start_width", "end_width"):
                    if vk in v:
                        num = _to_number(v.get(vk))
                        if num is not None:
                            entry[vk] = num
            if entry:
                norm_verts.append(entry)
        if norm_verts:
            geom["vertices"] = norm_verts

    cps = raw_geom.get("control_points")
    if isinstance(cps, list) and cps:
        pts = [_as_point3(c) for c in cps]
        pts = [p for p in pts if p is not None]
        if pts:
            geom["control_points"] = pts

    return geom


# --- stable entity identity -------------------------------------------------

def _stable_number_token(value):
    """Return a canonical text token for numeric identity hashing."""
    rounded = round(float(value), 6)
    if abs(rounded) < STABLE_ID_FLOAT_EPSILON:
        rounded = 0.0
    token = f"{rounded:.6f}".rstrip("0").rstrip(".")
    if token in ("", "-0"):
        return "0"
    return token


def _normalize_for_stable_hash(value, *, geometry_kind=None, parent_key=""):
    """Normalize nested payloads into a deterministic structure for hashing."""
    if value is None or isinstance(value, bool):
        return value
    if isinstance(value, (int, float)):
        return _stable_number_token(value)
    if isinstance(value, str):
        return value
    if isinstance(value, list):
        out = []
        for item in value:
            norm = _normalize_for_stable_hash(
                item, geometry_kind=geometry_kind, parent_key=parent_key)
            if norm in ({}, []):
                continue
            out.append(norm)
        return out
    if isinstance(value, dict):
        out = {}
        for key in sorted(value):
            if parent_key == "attributes" and key in _STABLE_ID_NESTED_HANDLE_KEYS:
                continue
            if geometry_kind and key in _STABLE_ID_GEOMETRY_HANDLE_KEYS:
                continue
            if geometry_kind == "viewport" and key in _STABLE_ID_VIEWPORT_GEOMETRY_EXCLUDES:
                continue
            norm = _normalize_for_stable_hash(
                value[key], geometry_kind=geometry_kind, parent_key=key)
            if norm in ({}, []):
                continue
            out[key] = norm
        return out
    return str(value)


def stable_identity_payload(entity: dict) -> dict:
    """Return the canonical content payload that defines an entity's stable identity."""
    geometry = entity.get("geometry") or {}
    geometry_kind = str(geometry.get("kind", "unsupported") or "unsupported")
    attrs = {"space": str(entity.get("space", "model") or "model")}
    if entity.get("layout"):
        attrs["layout"] = str(entity["layout"])
    # linetype/color_index/lineweight moved OUT of identity attrs when native
    # emission landed (PR #29 + supplement): they are display attributes now
    # excluded via _STABLE_ID_EXCLUDED_ENTITY_FIELDS above.
    for key in ("class", "visible"):
        if key in entity:
            attrs[key] = entity[key]
    payload = {
        "kind": {
            "dxf_name": str(entity.get("dxf_name", "") or ""),
            "geometry_kind": geometry_kind,
        },
        "layer": str(entity.get("layer", "") or ""),
        "geometry": _normalize_for_stable_hash(
            geometry, geometry_kind=geometry_kind, parent_key="geometry"),
        "attributes": _normalize_for_stable_hash(attrs),
    }
    extras = {}
    for key in sorted(entity):
        if key in _STABLE_ID_EXCLUDED_ENTITY_FIELDS:
            continue
        if key in ("class", "dxf_name", "geometry", "layer", "layout", "space",
                   "visible"):
            continue
        extras[key] = _normalize_for_stable_hash(entity[key])
    if extras:
        payload["extras"] = extras
    return payload


def compute_stable_id(entity: dict) -> str:
    """Compute a content-based stable id from normalized non-volatile entity data."""
    payload = stable_identity_payload(entity)
    blob = json.dumps(payload, ensure_ascii=False, sort_keys=True, separators=(",", ":"))
    return "sha256:" + hashlib.sha256(blob.encode("utf-8")).hexdigest()


def assign_stable_entity_identity(entities):
    """Attach stable_id + stable_id_ordinal to a normalized entity list in-place."""
    buckets = {}
    for entity in entities or []:
        stable_id = compute_stable_id(entity)
        entity["stable_id"] = stable_id
        buckets.setdefault(stable_id, []).append(entity)
    for stable_id, members in buckets.items():
        for ordinal, entity in enumerate(sorted(members, key=lambda e: str(e.get("handle", "")))):
            entity["stable_id"] = stable_id
            entity["stable_id_ordinal"] = ordinal
    return entities


def apply_stable_entity_identity(ir: dict) -> dict:
    """Ensure every emitted entity node carries the additive identity fields."""
    assign_stable_entity_identity(ir.get("entities") or [])
    for block_def in ir.get("block_definitions") or []:
        assign_stable_entity_identity(block_def.get("def_entities") or [])
    return ir


# --- entity normalization ------------------------------------------------------

def _derive_count_scope(entities: list) -> str:
    """Derive diagnostics.count_scope from the entity spaces actually present."""
    spaces = {e.get("space", "model") for e in entities}
    return "modelspace_and_paperspace" if "paper" in spaces else "modelspace"


def _normalize_xdata_blocks(raw_xdata: list) -> list:
    """Normalize entity XDATA into the schema's $defs.xdata_block form.

    Extractors ship XDATA in two shapes: the native database-graph emitter
    sends already-grouped blocks ({"app", "items": [{"code", "value"}]}),
    which pass through unchanged; the geometry-extract emitter sends a flat
    resbuf stream ({"type_code"|"code": <int>, "value": ...}) where group
    code 1001 -- the DXF XDATA registered-app marker -- opens one app's
    block. Items arriving before any 1001 marker are kept under an empty
    app name rather than dropped (no-fake-success).
    """
    blocks: list = []
    current = None
    for item in raw_xdata:
        if not isinstance(item, dict):
            continue
        if "app" in item:
            current = None
            blocks.append(item)
            continue
        code = item.get("type_code", item.get("code"))
        try:
            code = int(code)
        except (TypeError, ValueError):
            continue
        value = item.get("value")
        if code == 1001:
            current = {"app": "" if value is None else str(value), "items": []}
            blocks.append(current)
            continue
        if current is None:
            current = {"app": "", "items": []}
            blocks.append(current)
        current["items"].append({"code": code, "value": value})
    return blocks


def _normalize_entity(raw, source_block):
    """Map one dwg_geometry_extract entity to one IR entity (all required fields)."""
    handle = str(raw.get("handle", "") or "")
    dxf_name = str(raw.get("type", "") or "")
    runtime = raw.get("runtime_type")
    if isinstance(runtime, str) and runtime:
        cls = runtime
    else:
        cls = _DXF_TO_RUNTIME_CLASS.get(dxf_name.upper(), "AcDbEntity")

    layer = raw.get("layer")
    layer = str(layer) if layer is not None else ""

    raw_geom = raw.get("geometry") or {}
    geom = _normalize_geometry(raw_geom)
    bbox = _normalize_bbox(raw.get("bbox"), raw_geom)

    decoded = geom.get("kind") != "unsupported"

    entity: dict = {
        "handle": handle,
        "class": cls,
        "dxf_name": dxf_name,
        "owner_handle": str(raw.get("owner_handle", "") or ""),
        "space": "model",
        "layer": layer,
        "bbox": bbox,
        "geometry": geom,
        "source": {
            "extractor": source_block.get("extractor", ""),
            "engine_tier": source_block.get("engine_tier", ""),
            "route": source_block.get("route", ""),
            "decoded": decoded,
        },
    }

    obj_id = raw.get("object_id")
    if obj_id is not None and obj_id != "":
        entity["object_id"] = str(obj_id)
    layout = raw.get("layout")
    if layout:
        entity["layout"] = str(layout)
    # XDATA arrives as a flat resbuf stream from this extractor; the IR
    # legislates the per-app grouped form, so normalize on the way in.
    if isinstance(raw.get("xdata"), list) and raw["xdata"]:
        xdata_blocks = _normalize_xdata_blocks(raw["xdata"])
        if xdata_blocks:
            entity["xdata"] = xdata_blocks

    return entity


# --- public builder ------------------------------------------------------------

def build_ir_from_extract(extract: dict, summary: dict | None, source_meta: dict) -> dict:
    """Normalize a dwg_geometry_extract.v1 payload into a dwg_graph_ir.v1 dict.

    Args:
        extract: the extract payload (must carry ``entities``; may carry
            ``summary``, ``source``, ``extractor``, ``route``).
        summary: explicit summary override; falls back to ``extract['summary']``.
        source_meta: provenance to merge into ir.source (dwg_path, original_path,
            byte_size, sha256, extractor, engine_tier, route, ...).

    Returns:
        dict conforming to ariadne.dwg_graph_ir.v1. The truth gate
        (entity_count == len(entities)) holds by construction; the
        summary cross-check populates diagnostics.coverage + warnings.
    """
    extract = extract or {}
    summary = summary if summary is not None else (extract.get("summary") or {})
    source_meta = source_meta or {}

    entities_raw = extract.get("entities") or []

    # provenance: source_meta wins, extract.source/extractor/route fill gaps.
    extract_source = extract.get("source") or {}
    extractor = (
        source_meta.get("extractor")
        or extract.get("extractor")
        or extract_source.get("extractor")
        or "unknown"
    )
    route = source_meta.get("route") or extract.get("route") or ""
    engine_tier = source_meta.get("engine_tier") or extract_source.get("engine_tier") or ""

    source_block = {"extractor": extractor, "engine_tier": engine_tier, "route": route}

    entities = [_normalize_entity(e, source_block) for e in entities_raw]
    assign_stable_entity_identity(entities)

    # symbol_tables.layers from distinct entity layers (geometry_only fidelity).
    layer_names: list[str] = []
    seen_layers = set()
    for ent in entities:
        ln = ent.get("layer", "")
        if ln not in seen_layers:
            seen_layers.add(ln)
            layer_names.append(ln)
    layers = [{"name": ln} for ln in layer_names]

    # diagnostics: entity_count is the realized length (truth-gate numerator).
    entity_count = len(entities)
    entities_by_type: dict[str, int] = {}
    proxy_undecoded = 0
    for ent in entities:
        dxf = ent.get("dxf_name", "") or ""
        entities_by_type[dxf] = entities_by_type.get(dxf, 0) + 1
        if not ent["source"].get("decoded", True):
            proxy_undecoded += 1

    modelspace_count = summary.get("modelspace_count")
    match = (modelspace_count is not None) and (modelspace_count == entity_count)

    warnings: list[str] = []
    errors: list[str] = []
    if modelspace_count is None:
        warnings.append(
            "summary.modelspace_count absent; cannot cross-check entity count"
        )
    elif not match:
        warnings.append(
            f"entity count mismatch: realized {entity_count} != "
            f"summary.modelspace_count {modelspace_count}"
        )

    diagnostics = {
        "entity_count": entity_count,
        "count_scope": _derive_count_scope(entities),
        "realized_entity_count": entity_count,
        "entities_by_type": entities_by_type,
        "warnings": warnings,
        "errors": errors,
        "coverage": {
            "modelspace_count_from_summary": modelspace_count,
            "realized_entity_count": entity_count,
            "match": bool(match),
            "sections_present": ["entities", "layers"],
            "sections_skipped": [
                "header_vars", "block_definitions", "xdata",
                "dictionaries", "custom_objects",
            ],
            "proxy_or_undecoded_count": proxy_undecoded,
        },
        "engines": [
            {"extractor": extractor, "engine_tier": engine_tier, "entity_count": entity_count},
        ],
    }

    source = _build_source(source_meta, extract_source, extractor, engine_tier)

    ir = {
        "schema": IR_SCHEMA_ID,
        "ir_version": IR_PRODUCER_VERSION,
        "coverage_level": "geometry_only",
        "source": source,
        "database": {"header_vars": {}},
        "symbol_tables": {"layers": layers},
        "entities": entities,
        "diagnostics": diagnostics,
    }
    return apply_stable_entity_identity(ir)


def _build_source(source_meta, extract_source, extractor, engine_tier):
    """Assemble the IR source descriptor from source_meta + extract.source."""
    source: dict = {}
    # start from extract.source (string-keyed fields only), then overlay source_meta
    for key in (
        "dwg_path", "original_path", "dwg_name", "format", "dwg_version",
        "byte_size", "sha256", "mtime",
    ):
        if isinstance(extract_source, dict) and extract_source.get(key) is not None:
            source[key] = extract_source[key]
    for key, val in source_meta.items():
        if key in ("extractor", "engine_tier", "route"):
            continue
        if val is not None:
            source[key] = val
    source["extractor"] = extractor
    if engine_tier:
        # engine_tier on the source descriptor is an enum; only set when valid.
        if engine_tier in {
            "native_arx", "objectdbx", "managed", "accoreconsole_lisp", "dxf",
        }:
            source["engine_tier"] = engine_tier
    return source


# --- rich native database-graph builder (M02) ----------------------------------

# Native collectModelSpaceGraph emits dxf_name = the runtime class name
# (AcDbLine, AcDb2dPolyline, ...). Map it back to the (class, dxf_name, kind)
# triple the IR schema wants. Unknown classes pass through as class==dxf_name
# with geometry kind "unsupported" (no-fake-success).
_NATIVE_CLASS_TO_DXF_KIND = {
    "AcDbLine": ("LINE", "line"),
    "AcDbArc": ("ARC", "arc"),
    "AcDbCircle": ("CIRCLE", "circle"),
    "AcDbEllipse": ("ELLIPSE", "ellipse"),
    "AcDbPolyline": ("LWPOLYLINE", "lwpolyline"),
    "AcDb2dPolyline": ("POLYLINE", "polyline"),
    "AcDb3dPolyline": ("POLYLINE", "polyline"),
    "AcDbBlockReference": ("INSERT", "block_reference"),
    "AcDbMInsertBlock": ("INSERT", "block_reference"),
    "AcDbMText": ("MTEXT", "mtext"),
    "AcDbText": ("TEXT", "text"),
    "AcDbAttributeDefinition": ("ATTDEF", "attribute"),
    "AcDbAttribute": ("ATTRIB", "attribute"),
    "AcDbHatch": ("HATCH", "hatch"),
    "AcDbSpline": ("SPLINE", "spline"),
    "AcDbPoint": ("POINT", "point"),
    "AcDbSolid": ("SOLID", "solid"),
    # wS-solids/S8 fix (WaveS0 finding G1): AcDb3dSolid used to share the
    # IDENTICAL "solid" kind with the unrelated flat-2D AcDbSolid entity right
    # above -- a consumer filtering IR by geometry.kind could not tell a real
    # 3D solid from a 2D filled quad without also checking class/dxf_name.
    # Distinct "solid3d" kind; additive to schemas/dwg_graph_ir.v1.schema.json
    # (geometry already declares additionalProperties:true).
    "AcDb3dSolid": ("3DSOLID", "solid3d"),
    "AcDbRegion": ("REGION", "region"),
    # wS-solids/S8: AcDbSurface/AcDbNurbSurface/AcDbBody previously had NO
    # entry at all -- geometry.kind fell through to "unsupported" (WaveS0
    # finding G1/G3). AcDbNurbSurface DERIVES from AcDbSurface but this dict
    # is keyed on the native reader's own most-derived dxf_name string (see
    # collectEntitiesFromBlock's cast-order comment in AriadneNativeJob.cpp),
    # not a cast chain, so no ordering hazard here -- both keys are exact,
    # disjoint string matches.
    # LIVE-VERIFIED CORRECTION (same wave): AcDbSurface is an ABSTRACT
    # ObjectARX base class -- no entity can ever report this exact class
    # name, so this entry can never fire; kept only as documentation of
    # intent. write.entity.surface's AcDbSurface::createFrom(profile, ...)
    # actually returns a concrete AcDbPlaneSurface for the flat closed
    # profile this handler builds (confirmed via a live case_result.json:
    # "class":"AcDbPlaneSurface", geometry.kind was silently "unsupported"
    # before this line was added) -- THAT is the key that must be mapped for
    # write.entity.surface's real output. A future op that produces a
    # different concrete AcDbSurface subclass (AcDbExtrudedSurface/
    # AcDbLoftedSurface/AcDbRevolvedSurface/AcDbSweptSurface) needs its own
    # entry, live-verified the same way -- do not assume this one covers them.
    "AcDbSurface": ("SURFACE", "surface"),
    "AcDbPlaneSurface": ("SURFACE", "surface"),
    "AcDbNurbSurface": ("NURBSURFACE", "nurbsurface"),
    "AcDbBody": ("BODY", "body"),
    "AcDbViewport": ("VIEWPORT", "viewport"),
    "AcDbRotatedDimension": ("DIMENSION", "dimension"),
    "AcDbAlignedDimension": ("DIMENSION", "dimension"),
    "AcDbRadialDimension": ("DIMENSION", "dimension"),
    "AcDbDiametricDimension": ("DIMENSION", "dimension"),
    "AcDbDimension": ("DIMENSION", "dimension"),
    "AcDbOrdinateDimension": ("DIMENSION", "dimension"),
    "AcDbArcDimension": ("DIMENSION", "dimension"),
    "AcDb2LineAngularDimension": ("DIMENSION", "dimension"),
    "AcDb3PointAngularDimension": ("DIMENSION", "dimension"),
    "AcDbLeader": ("LEADER", "leader"),
    "AcDbMLeader": ("MULTILEADER", "leader"),
    # w3-wbug: AcDbMline's "vertices" (plain [x,y,z] array, no bulge) and
    # "closed" are BOTH already lifted by _geometry_from_native_entity's
    # existing generic handling (same shapes AcDbLeader/AcDb2dPolyline already
    # use) -- this class-map entry is the only change needed here.
    "AcDbMline": ("MLINE", "mline"),
    # w3-simple1: AcDbRay/AcDbXline's "base_point"/"unit_dir" (both plain
    # point3 fields) are already lifted by _geometry_from_native_entity's
    # generic point-field allowlist below -- this class-map entry is the
    # only change needed here for each.
    "AcDbRay": ("RAY", "ray"),
    "AcDbXline": ("XLINE", "xline"),
    # w3-pmesh: AcDbPolygonMesh serializes to DXF as a POLYLINE record too
    # (like AcDb2dPolyline/AcDb3dPolyline above -- distinguished on disk only
    # by its group-70 flags), but its geometry shape (m_size/n_size/m_closed/
    # n_closed grid, no per-vertex bulge) is unrelated to "polyline"'s, hence
    # its own "polygon_mesh" kind.
    "AcDbPolygonMesh": ("POLYLINE", "polygon_mesh"),
    # w3-pfmesh: AcDbPolyFaceMesh serializes to DXF as a POLYLINE record too
    # (same group-70-flag-distinguished convention as AcDb2dPolyline/AcDb3d
    # Polyline/AcDbPolygonMesh above), but its geometry shape (a plain vertex
    # list PLUS a "faces" array of per-face vertex-index tuples -- no m_size/
    # n_size grid, no bulge) is unrelated to any of theirs, hence its own
    # "poly_face_mesh" kind.
    "AcDbPolyFaceMesh": ("POLYLINE", "poly_face_mesh"),
    "AcDbRadialDimensionLarge": ("DIMENSION", "dimension"),
    # p8-simple2: AcDbFace/AcDbTrace, the other two flat 4-point entities
    # alongside AcDbSolid above (already mapped to dxf_name "SOLID"/kind
    # "solid" from an earlier batch -- unchanged here, its own geometry lift
    # just gained p0..p3 below). AcDbFace's DXF record is "3DFACE" (not
    # "FACE"); AcDbTrace's is "TRACE".
    "AcDbFace": ("3DFACE", "face3d"),
    "AcDbTrace": ("TRACE", "trace"),
    # wA-cert: AcDbWipeout IS-A AcDbRasterImage (dbwipe.h) but the native
    # collector cast-checks it FIRST (more-derived-first, same rule this
    # class-map's own AcDbRotatedDimension-before-generic-dimension entries
    # already follow) so its raw dxf_name is always the distinct string
    # "AcDbWipeout", never "AcDbRasterImage" -- no ambiguity here.
    "AcDbRasterImage": ("IMAGE", "rasterimage"),
    "AcDbWipeout": ("WIPEOUT", "wipeout"),
    "AcDbMPolygon": ("MPOLYGON", "mpolygon"),
    "AcDbOle2Frame": ("OLE2FRAME", "ole2frame"),
}


def _geometry_from_native_entity(raw: dict, kind: str) -> dict:
    """Lift a native graph entity's inline geometry fields into an IR geometry dict.

    The native collector writes geometry inline on the entity record (start/end,
    center/radius/angles, position/scale/rotation/block_name, text, vertices,
    TEXT alignment state (is_default_alignment/horizontal_mode/vertical_mode/
    alignment_point),
    T3a: major_axis/radius_ratio, height, xline1_point/xline2_point/
    dim_line_point/measurement. T3a-batch2: degree/fit_points (spline),
    chord_point/far_chord_point (radial/diametric dims); NOT leader_length --
    see _entity_from_native, it is lifted top-level instead. T3a-batch3:
    defining_point/leader_end_point/use_x_axis (ordinate dim); NOT origin --
    see _entity_from_native, it is lifted top-level instead. Also T3a-batch3:
    has_arrow_head/splined (AcDbLeader) -- reuses the existing generic
    "vertices" lift below, no change needed there). w3-dimarc: arc_point
    (AcDbArcDimension, reuses center/xline1_point/xline2_point/measurement,
    already lifted). w3-ang2: xline1_start/xline1_end/xline2_start/xline2_end
    (AcDb2LineAngularDimension; arc_point/measurement reuse the existing
    lifts). w3-ang3: AcDb3PointAngularDimension reuses center/xline1_point/
    xline2_point/arc_point/measurement verbatim (identical ctor-arg shape to
    AcDbArcDimension) -- no allowlist change needed, only the class-map entry
    above. w3-pmesh: m_size/n_size (numbers) + m_closed/n_closed (booleans)
    for AcDbPolygonMesh; its plain [x,y,z] "vertices" (no bulge) reuse the
    existing generic vertices lift below, zero change needed there. w3-pfmesh:
    AcDbPolyFaceMesh's "vertices" reuse that same generic lift too; its
    "faces" (per-face vertex-index arrays, no point/bulge shape at all) get
    their own passthrough below, the same shape "loops" already uses.
    w3-radl: AcDbRadialDimensionLarge reuses center/chord_point/measurement
    verbatim (identical semantic to AcDbRadialDimension above) and adds two
    new point keys, override_center/jog_point, plus a new number key,
    jog_angle -- all three are this class's own jog-symbol placement args,
    with no prior-batch equivalent.
    p4-poly2d: AcDb2dPolyline (the TRUE legacy 2D polyline, "kind": "polyline",
    distinct from LWPOLYLINE's "kind": "lwpolyline") adds three entity-level
    number keys -- elevation/default_start_width/default_end_width -- direct
    setElevation/setDefaultStartWidth/setDefaultEndWidth echoes, and extends
    the existing generic "vertices" lift below with two new per-vertex number
    keys, start_width/end_width, alongside the "bulge" it already carried;
    harmless for every other vertex-bearing kind (AcDb3dPolyline/
    AcDbPolygonMesh/AcDbPolyFaceMesh's plain [x,y,z] vertices never carry
    these keys, so they normalize exactly as before).
    Returns an IR geometry dict with a valid ``kind``; unrepresented kinds get
    a geometry that carries only ``kind`` (decoded=False is decided by the
    caller).
    """
    geom: dict = {"kind": kind}
    for key in ("start", "end", "center", "position", "alignment_point", "scale", "normal",
                "major_axis", "xline1_point", "xline2_point", "dim_line_point",
                "chord_point", "far_chord_point", "defining_point", "leader_end_point",
                "arc_point", "xline1_start", "xline1_end", "xline2_start", "xline2_end",
                "override_center", "jog_point", "base_point", "unit_dir",
                # p8-simple2: AcDbFace/AcDbSolid/AcDbTrace's 4 flat vertices,
                # keyed exactly like the write.entity.face/solid2d/trace job
                # args (m08g_handlers.inc) so the roundtrip diff is direct.
                "p0", "p1", "p2", "p3",
                # wA-cert: AcDbRasterImage/AcDbWipeout's plane orientation
                # direction vectors (getOrientation's u/v) -- not points, but
                # this lift is a bare [x,y,z] normalize with no positional
                # semantics attached, so reusing it for vectors is exact
                # (same idiom "normal"/"unit_dir" above already establish for
                # other vector fields). "origin" is NOT in this shared tuple
                # (see the kind-gated lift just below) -- a raw "origin" key
                # is ALSO used, unrelated, by AcDbOrdinateDimension for a
                # value that is deliberately top-level-only, never inside
                # geometry (test_ir_builder.py::
                # test_ordinate_dimension_lifts_points_and_top_level_origin
                # asserts this for every kind, not just ordinate dimensions --
                # an earlier attempt to add "origin" to this shared tuple
                # broke that test; a blanket lift here would be wrong).
                "u_vector", "v_vector"):
        pt = _as_point3(raw.get(key))
        if pt is not None:
            geom[key] = pt
    # wA-cert: rasterimage/wipeout's own plane origin DOES belong inside
    # geometry (needed for the P-gate fingerprint -- live-verified via
    # attended_lane.py's expect_rasterimage/expect_wipeout, both certified
    # diff=0). Kind-gated rather than added to the shared tuple above,
    # specifically to NOT collide with AcDbOrdinateDimension's unrelated,
    # deliberately-top-level-only "origin" (same raw field name, different
    # entities, different P-gate treatment).
    if kind in ("rasterimage", "wipeout"):
        pt = _as_point3(raw.get("origin"))
        if pt is not None:
            geom["origin"] = pt
    radius = _to_number(raw.get("radius"))
    if radius is not None:
        geom["radius"] = radius
    for nk, ik in (("start_angle", "start_angle"), ("end_angle", "end_angle"),
                   ("rotation", "rotation"), ("radius_ratio", "radius_ratio"),
                   ("height", "height"), ("measurement", "measurement"),
                   ("degree", "degree"), ("m_size", "m_size"), ("n_size", "n_size"),
                   ("jog_angle", "jog_angle"), ("elevation", "elevation"),
                   ("default_start_width", "default_start_width"),
                   ("default_end_width", "default_end_width"),
                   # #35 supplement: AcDbPolyline constant width. PR #29's native
                   # side emits const_width but the numeric allow-list here was
                   # never taught it, so the lift silently DROPPED it (the
                   # per-vertex start_width/end_width lift below already worked).
                   ("const_width", "const_width"),
                   # a1-hatchread: AcDbHatch's own plane/pattern/gradient
                   # numbers. pattern_type/hatch_style/gradient_type are
                   # AutoCAD enum ordinals (AcDbHatch::HatchPatternType/
                   # HatchStyle/GradientPatternType), passed through as
                   # plain numbers like radius_ratio etc. above -- no
                   # string translation table maintained on this side.
                   ("pattern_angle", "pattern_angle"),
                   ("pattern_scale", "pattern_scale"), ("pattern_type", "pattern_type"),
                   ("hatch_style", "hatch_style"), ("gradient_type", "gradient_type"),
                   ("gradient_angle", "gradient_angle"),
                   # wA-cert: AcDbRasterImage/AcDbWipeout's clip_boundary_type
                   # (ClipBoundaryType enum ordinal, same plain-number-passthrough
                   # convention as pattern_type/hatch_style above) and
                   # AcDbMPolygon's loop_count (numMPolygonLoops()).
                   ("clip_boundary_type", "clip_boundary_type"),
                   # #68: AcDbMText attachment point (1-9; 5 = middle-center) and
                   # defined box width -- without the attachment point the text
                   # anchors top-left and renders offset (most visible on
                   # dimension text, which is middle-anchored).
                   ("attachment_point", "attachment_point"),
                   ("width", "width"),
                   ("loop_count", "loop_count"),
                   ("ole_type", "ole_type"),
                   ("ole_version", "ole_version")):
        num = _to_number(raw.get(nk))
        if num is not None:
            geom[ik] = num
    # #63: TextHorzMode/TextVertMode are enum ordinals, not arbitrary floats.
    # Keep them explicit in the IR so the builder can restore non-default
    # alignment without looking at the alignment-point coordinates.
    for nk in ("horizontal_mode", "vertical_mode"):
        mode = _to_number(raw.get(nk))
        if mode is not None:
            geom[nk] = int(mode)
    if isinstance(raw.get("is_default_alignment"), bool):
        geom["is_default_alignment"] = raw["is_default_alignment"]
    if raw.get("text") is not None:
        geom["text"] = str(raw.get("text"))
    if raw.get("block_name") is not None:
        geom["block_name"] = str(raw.get("block_name"))
    if kind == "block_reference" and "block_record_handle" in raw:
        geom["block_record_handle"] = raw["block_record_handle"]
    if "vertex_count" in raw:
        # Profile population receipt: preserve the native iterator/numVerts
        # member count verbatim. Do not coerce malformed strings into integers;
        # schema + semantic equality must fail closed.
        geom["vertex_count"] = raw["vertex_count"]

    # E212 Phase A: pinned native scene-v2 semantics. Membership checks are
    # load-bearing here: null is an explicit contract value for
    # legacy_polyline_type, dynamic_evaluated_btr_handle, and
    # xref_source_sha256, not an absent field to drop.
    if "coordinates_frame" in raw:
        geom["coordinates_frame"] = raw["coordinates_frame"]
    if "legacy_polyline_type" in raw:
        geom["legacy_polyline_type"] = raw["legacy_polyline_type"]
    if "plane_basis_owner" in raw:
        raw_basis = raw["plane_basis_owner"]
        if isinstance(raw_basis, dict):
            # Preserve unknown keys so the closed profile schema rejects an
            # unsafe/future semantic extension instead of this lift hiding it.
            basis = dict(raw_basis)
            for point_key in ("origin", "x_axis", "y_axis", "normal"):
                if point_key in raw_basis:
                    point = _strict_native_profile_point3(raw_basis[point_key])
                    if point is not None:
                        basis[point_key] = point
            for literal_key in ("handedness", "positive_angle"):
                if literal_key in raw_basis:
                    basis[literal_key] = raw_basis[literal_key]
            geom["plane_basis_owner"] = basis
        else:
            # Preserve null/malformed values so profile schema/admission fails
            # closed instead of silently erasing the native producer's claim.
            geom["plane_basis_owner"] = raw_basis
    if "definition_to_owner_transform" in raw:
        raw_matrix = raw["definition_to_owner_transform"]
        matrix_values = (
            [_strict_native_profile_number(value) for value in raw_matrix]
            if isinstance(raw_matrix, list) and len(raw_matrix) == 16 else None)
        if (matrix_values is not None
                and all(value is not None for value in matrix_values)):
            geom["definition_to_owner_transform"] = matrix_values
        else:
            geom["definition_to_owner_transform"] = raw_matrix
    if "transform_convention" in raw:
        geom["transform_convention"] = raw["transform_convention"]
    if "instance_semantics" in raw:
        raw_semantics = raw["instance_semantics"]
        if isinstance(raw_semantics, dict):
            # Same fail-closed rule as plane_basis_owner: keep unknown keys for
            # additionalProperties:false to see and reject.
            semantics = dict(raw_semantics)
            for string_key in ("mode", "xclip"):
                if string_key in raw_semantics:
                    semantics[string_key] = raw_semantics[string_key]
            for count_key in ("row_count", "column_count"):
                if count_key in raw_semantics:
                    value = _strict_native_profile_number(raw_semantics[count_key])
                    semantics[count_key] = (
                        int(value) if value is not None and value.is_integer()
                        else raw_semantics[count_key])
            for spacing_key in ("row_spacing", "column_spacing"):
                if spacing_key in raw_semantics:
                    value = _strict_native_profile_number(raw_semantics[spacing_key])
                    semantics[spacing_key] = (
                        raw_semantics[spacing_key] if value is None else value)
            for nullable_key in (
                    "dynamic_evaluated_btr_handle", "xref_source_sha256"):
                if nullable_key in raw_semantics:
                    semantics[nullable_key] = raw_semantics[nullable_key]
            geom["instance_semantics"] = semantics
        else:
            geom["instance_semantics"] = raw_semantics

    if raw.get("pattern_name") is not None:
        geom["pattern_name"] = str(raw.get("pattern_name"))
    if raw.get("gradient_name") is not None:
        geom["gradient_name"] = str(raw.get("gradient_name"))
    # wA-cert: AcDbRasterImage/AcDbWipeout's backing AcDbRasterImageDef source
    # file path (may be non-ASCII -- the native side already converts via
    # wideToUtf8, this is a plain str passthrough, same idiom pattern_name/
    # gradient_name above use).
    if raw.get("source_file_name") is not None:
        geom["source_file_name"] = str(raw.get("source_file_name"))
    if raw.get("ole_user_type") is not None:
        geom["ole_user_type"] = str(raw.get("ole_user_type"))
    if "ole_data_b64" in raw:
        geom["ole_data_b64"] = (
            None if raw["ole_data_b64"] is None else str(raw["ole_data_b64"]))
    if "ole_data_sha256" in raw:
        geom["ole_data_sha256"] = (
            None if raw["ole_data_sha256"] is None else str(raw["ole_data_sha256"]))
    if "ole_data_bytes" in raw:
        value = _to_number(raw["ole_data_bytes"])
        geom["ole_data_bytes"] = None if value is None else int(value)
    if raw.get("ole_data_unavailable_reason") is not None:
        geom["ole_data_unavailable_reason"] = str(raw["ole_data_unavailable_reason"])
    # p3-insattr: ATTDEF/ATTRIB-specific fields (kind == "attribute", both
    # AcDbAttributeDefinition and AcDbAttribute per _NATIVE_CLASS_TO_DXF_KIND
    # above) -- tag/prompt are plain strings; the four ATTDEF/ATTRIB mode
    # flags are booleans the native side only emits when true/false is known
    # (never guessed), so isinstance(bool) is the correct presence test here,
    # same idiom "closed"/"has_arrow_head"/"splined" already use below.
    if raw.get("tag") is not None:
        geom["tag"] = str(raw.get("tag"))
    if raw.get("prompt") is not None:
        geom["prompt"] = str(raw.get("prompt"))
    for flag_key in ("constant", "invisible", "verifiable", "preset"):
        if isinstance(raw.get(flag_key), bool):
            geom[flag_key] = raw[flag_key]
    # p3-insattr: INSERT's own "attributes" convenience array (ATTRIB tag/
    # value/position/height grouped on the owning block_reference geometry --
    # mirrors schemas/dwg_graph_ir.v1.schema.json's $defs/block_reference.
    # attributes[] shape). The same ATTRIB data also round-trips as its own
    # top-level entity (kind=="attribute") via the class-map above; this is a
    # convenience projection, not the only place it lives.
    raw_attrs = raw.get("attributes")
    if isinstance(raw_attrs, list) and raw_attrs:
        norm_attrs = []
        for one_attr in raw_attrs:
            if not isinstance(one_attr, dict):
                continue
            item: dict = {}
            if one_attr.get("tag") is not None:
                item["tag"] = str(one_attr["tag"])
            if one_attr.get("value") is not None:
                item["value"] = str(one_attr["value"])
            if one_attr.get("handle"):
                item["handle"] = str(one_attr["handle"])
            attr_pt = _as_point3(one_attr.get("position"))
            if attr_pt is not None:
                item["position"] = attr_pt
            attr_height = _to_number(one_attr.get("height"))
            if attr_height is not None:
                item["height"] = attr_height
            if item:
                norm_attrs.append(item)
        if norm_attrs:
            geom["attributes"] = norm_attrs
    if isinstance(raw.get("closed"), bool):
        geom["closed"] = raw["closed"]
    if isinstance(raw.get("use_x_axis"), bool):
        geom["use_x_axis"] = raw["use_x_axis"]
    if isinstance(raw.get("has_arrow_head"), bool):
        geom["has_arrow_head"] = raw["has_arrow_head"]
    if isinstance(raw.get("splined"), bool):
        geom["splined"] = raw["splined"]
    if isinstance(raw.get("m_closed"), bool):
        geom["m_closed"] = raw["m_closed"]
    if isinstance(raw.get("n_closed"), bool):
        geom["n_closed"] = raw["n_closed"]
    # p8-simple2: AcDbFace's 4 edge-visibility flags (isEdgeVisibleAt) --
    # a fixed-length bool array, same bare passthrough shape "faces" below
    # uses for AcDbPolyFaceMesh's per-face index arrays.
    edge_vis = raw.get("edge_visibility")
    if isinstance(edge_vis, list) and edge_vis:
        geom["edge_visibility"] = [bool(v) for v in edge_vis]
    # a1-hatchread: AcDbHatch booleans (pattern_double/is_solid_fill/
    # is_associative/is_gradient) -- read-only surface, no roundtrip-create
    # equivalent (write.entity.hatch is attended-gated on this build; see
    # build_log.md), so this is verified via cross-oracle DXF comparison
    # instead of a create->re-extract P-gate diff like closed/m_closed above.
    # hatch-origin cert (2026-07-09): AcDbHatch::originPoint() [x, y] -- the
    # per-hatch pattern phase anchor (HPORIGIN). Live-verified round-trip:
    # setOriginPoint([123.5, -77.25]) -> re-extract [123.5, -77.25] exactly
    # (runs/hatch_origin_cert2_20260709; the native emit existed but THIS
    # whitelist dropped the key). Same bare [x, y] passthrough shape as
    # clip_boundary's pairs below.
    pattern_origin = raw.get("pattern_origin")
    if (isinstance(pattern_origin, list) and len(pattern_origin) >= 2
            and all(isinstance(v, (int, float)) for v in pattern_origin[:2])):
        geom["pattern_origin"] = [float(pattern_origin[0]), float(pattern_origin[1])]
    assoc_source_handles = raw.get("assoc_source_handles")
    # Contract (docs/ASSOC_RELINK_DESIGN.md): array-of-arrays aligned to
    # loops[] -- assoc_source_handles[i] lists the source handles of loop i.
    # Flat lists (the rejected hatch-level getAssocObjIds shape, 0/66 on the
    # 1.dwg census) and mixed types are dropped as malformed.
    if (isinstance(assoc_source_handles, list) and assoc_source_handles
            and all(isinstance(loop, list)
                    and all(isinstance(v, str) for v in loop)
                    for loop in assoc_source_handles)):
        geom["assoc_source_handles"] = assoc_source_handles
    if isinstance(raw.get("pattern_double"), bool):
        geom["pattern_double"] = raw["pattern_double"]
    if isinstance(raw.get("is_solid_fill"), bool):
        geom["is_solid_fill"] = raw["is_solid_fill"]
    if isinstance(raw.get("is_associative"), bool):
        geom["is_associative"] = raw["is_associative"]
    if isinstance(raw.get("is_gradient"), bool):
        geom["is_gradient"] = raw["is_gradient"]
    # wA-cert: AcDbRasterImage/AcDbWipeout's frame-display flag -- same
    # present-only-when-known bool idiom as is_solid_fill/is_gradient above.
    if isinstance(raw.get("frame_on"), bool):
        geom["frame_on"] = raw["frame_on"]
    verts = raw.get("vertices")
    if isinstance(verts, list):
        norm = []
        for v in verts:
            pt = _as_point3(v)
            if pt is not None:
                norm.append({"point": pt})
            elif isinstance(v, dict) and isinstance(v.get("point"), list):
                pt = _as_point3(v.get("point"))
                if pt is not None:
                    item = {"point": pt}
                    bulge = _to_number(v.get("bulge"))
                    if bulge is not None:
                        item["bulge"] = bulge
                    # p4-poly2d: AcDb2dPolyline's per-vertex start_width/end_width
                    # (see _geometry_from_native_entity's docstring); absent for
                    # every other vertex-bearing kind's plain vertex dict.
                    start_w = _to_number(v.get("start_width"))
                    if start_w is not None:
                        item["start_width"] = start_w
                    end_w = _to_number(v.get("end_width"))
                    if end_w is not None:
                        item["end_width"] = end_w
                    norm.append(item)
        if norm or not verts:
            # Empty planar polylines are still an explicit vertex population,
            # not an absent payload under the E212 structural profile.
            geom["vertices"] = norm
    # T3a-batch2: a spline's fit points -- distinct from "vertices" (which
    # always means an owning polyline/curve's own defining vertices, with an
    # optional per-vertex bulge); fit points are the plain [x,y,z] points a
    # fit-point AcDbSpline interpolates through, with no bulge concept.
    fit_pts = raw.get("fit_points")
    if isinstance(fit_pts, list) and fit_pts:
        norm_fp = []
        for v in fit_pts:
            pt = _as_point3(v)
            if pt is not None:
                norm_fp.append(pt)
        if norm_fp:
            geom["fit_points"] = norm_fp
    # Hatch pattern-definition lines are already structured by the native
    # extractor; keep them verbatim so .pat synthesis remains the single
    # degrees-conversion site for their angle values.
    pattern_defs = raw.get("pattern_definitions")
    if isinstance(pattern_defs, list) and pattern_defs:
        geom["pattern_definitions"] = pattern_defs
    loops = raw.get("loops")
    if isinstance(loops, list) and loops:
        geom["loops"] = loops
    # w3-pfmesh: AcDbPolyFaceMesh's per-face vertex-index arrays (e.g.
    # [1, 2, 3, 4]) -- unlike "vertices", these are indices, not points, so
    # they get a bare passthrough with no _as_point3 normalization, the same
    # zero-transform shape "loops" already uses above.
    faces = raw.get("faces")
    if isinstance(faces, list) and faces:
        geom["faces"] = faces
    # wA-cert: AcDbRasterImage/AcDbWipeout's pixel [width, height] pair --
    # a fixed 2-element number array, not a point (no z) and not an index
    # list, so it gets its own small handler rather than joining an
    # existing tuple/passthrough above.
    img_size = raw.get("image_size")
    if isinstance(img_size, list) and len(img_size) == 2:
        w = _to_number(img_size[0])
        h = _to_number(img_size[1])
        if w is not None and h is not None:
            geom["image_size"] = [w, h]
    # wA-cert: AcDbRasterImage/AcDbWipeout's clip boundary vertices -- same
    # bare zero-transform passthrough shape "loops" already uses above. The
    # native side emits [x, y] pairs (AcGePoint2dArray -- the clip boundary
    # is defined in the image's own local plane, no elevation component
    # exists at the API level), unlike "loops"' [x, y, elevation] triples.
    clip_boundary = raw.get("clip_boundary")
    if isinstance(clip_boundary, list) and clip_boundary:
        geom["clip_boundary"] = clip_boundary
    frame_corners = raw.get("frame_corners")
    if isinstance(frame_corners, list) and frame_corners:
        geom["frame_corners"] = [
            point for point in (_as_point3(value) for value in frame_corners)
            if point is not None
        ]
    return geom


def _entity_from_native(raw: dict, source_block: dict) -> dict:
    """Map one native graph entity record to one IR entity (all required fields)."""
    handle = str(raw.get("handle", "") or "")
    native_class = str(raw.get("dxf_name", "") or "")  # native dxf_name == class name
    dxf_name, kind = _NATIVE_CLASS_TO_DXF_KIND.get(
        native_class, (native_class or "UNKNOWN", "unsupported"))
    layer = str(raw.get("layer", "") or "")
    geom = _geometry_from_native_entity(raw, kind)
    # wS-solids/S8 fix: this used to hardcode None, silently discarding
    # whatever bbox the native side emitted and ALWAYS falling back to
    # deriving one from geometry points. Harmless for every pre-existing
    # entity kind (none of them ever emitted a native "bbox" key -- verified:
    # AriadneNativeJob.cpp's bboxJsonField, added this wave for the 5 ASM/
    # solids classes, is the ONLY "bbox" JSON emitter in the whole native
    # codebase), but it silently zeroed out the S8 cast branches' bbox for
    # solid3d/surface/nurbsurface/region/body -- those kinds have no start/
    # end/center/vertices geometry fields for _normalize_bbox to fall back
    # to, so raw.get("bbox") is their ONLY extents signal.
    bbox = _normalize_bbox(raw.get("bbox"), geom)
    decoded = kind != "unsupported"

    entity: dict = {
        "handle": handle,
        "class": native_class or "AcDbEntity",
        "dxf_name": dxf_name,
        "owner_handle": str(raw.get("owner_handle", "") or ""),
        "space": str(raw.get("space", "model") or "model"),
        "layer": layer,
        "bbox": bbox,
        "geometry": geom,
        "source": {
            "extractor": source_block.get("extractor", ""),
            "engine_tier": source_block.get("engine_tier", ""),
            "route": source_block.get("route", ""),
            "decoded": decoded,
        },
    }
    # #24/#28: raw per-entity color from the native emitter -- color_index (raw
    # ACI including the sentinels 256=ByLayer and 0=ByBlock), color_method, and a
    # true_color RGB triple when the entity uses a 24-bit color. Passthrough so a
    # consumer can resolve the real display color (ByLayer -> layer color,
    # ByBlock -> owning INSERT's color, else the explicit ACI / true color).
    # `is not None` (not truthiness) because ByBlock's color_index is 0. Older
    # native modules that predate the emit simply omit these -> fields absent.
    if raw.get("color_index") is not None:
        entity["color_index"] = int(raw["color_index"])
    if raw.get("color_method"):
        entity["color_method"] = str(raw["color_method"])
    if isinstance(raw.get("true_color"), dict):
        entity["true_color"] = raw["true_color"]
    # #64: per-entity linetype (name) + lineweight, for dashed/thick rendering.
    if raw.get("linetype"):
        entity["linetype"] = str(raw["linetype"])
    if raw.get("lineweight") is not None:
        entity["lineweight"] = int(raw["lineweight"])
    # #27: XCLIP clip boundary (AcDbSpatialFilter) emitted by the native side for
    # block references that carry one -- boundary points, enabled/inverted flags,
    # normal, front/back clip. Absent for entities with no spatial filter.
    if isinstance(raw.get("xclip"), dict):
        entity["xclip"] = raw["xclip"]
    if raw.get("block_record_handle"):
        entity["block_record_handle"] = str(raw["block_record_handle"])
    if isinstance(raw.get("xdata"), list) and raw["xdata"]:
        xdata_blocks = _normalize_xdata_blocks(raw["xdata"])
        if xdata_blocks:
            entity["xdata"] = xdata_blocks
    if raw.get("extension_dictionary_handle"):
        entity["extension_dictionary_handle"] = str(raw["extension_dictionary_handle"])
    # T3a: a dimension's defining anonymous block (*Dn) id/name -- deliberately
    # a top-level field, NOT inside "geometry": *Dn increments with the live
    # drawing's pre-existing anonymous-block count, so it is not derivable from
    # an op's own args alone and must never enter the geometry P-gate's
    # fingerprint (see op_roundtrip_probe.py's _expect_create_dimension).
    if raw.get("dim_block_handle"):
        entity["dim_block_handle"] = str(raw["dim_block_handle"])
    if raw.get("dim_block_name"):
        entity["dim_block_name"] = str(raw["dim_block_name"])
    # T3a-batch2: a radial/diametric dimension's leader_length -- LIVE-
    # DISCOVERED (2026-07-02 T3a-batch2 re-cert) to NOT survive as a ctor-arg
    # echo: AutoCAD recomputes/resets it (observed 5.0 -> 0.0 for a
    # chord_point 10 units from center, well within default text/arrow size,
    # where no leader is actually needed) as part of its own internal
    # leader-needed heuristic -- not derivable from this op's own args alone.
    # Deliberately top-level, NOT inside "geometry", same treatment as
    # dim_block_handle/name (see op_roundtrip_probe.py's
    # _expect_create_dimension_radial/_diametric).
    leader_length = _to_number(raw.get("leader_length"))
    if leader_length is not None:
        entity["leader_length"] = leader_length
    # T3a-batch2: a fit-point spline's NURBS-basis representation (control
    # points + knot vector) -- deliberately top-level, NOT inside "geometry",
    # for the same reason dim_block_handle/name are: AutoCAD derives them via
    # its own proprietary fit-to-NURBS conversion, not from write.entity.
    # spline's own args alone, so they must never enter the geometry P-gate's
    # fingerprint (see op_roundtrip_probe.py's _expect_create_spline).
    if isinstance(raw.get("spline_control_points"), list) and raw["spline_control_points"]:
        entity["spline_control_points"] = raw["spline_control_points"]
    if isinstance(raw.get("spline_knots"), list) and raw["spline_knots"]:
        entity["spline_knots"] = raw["spline_knots"]
    # T3a-batch3: an ordinate dimension's origin() -- NOT a write.entity.dim.
    # ordinate ctor arg (the handler never calls setOrigin), so it is not
    # derivable from this op's own args alone. Deliberately top-level, NOT
    # inside "geometry", same treatment as dim_block_handle/name (see
    # op_roundtrip_probe.py's _expect_create_dimension_ordinate).
    origin = _as_point3(raw.get("origin"))
    if origin is not None:
        entity["origin"] = origin
    return entity


def _normalize_block_definitions(raw_block_defs, source_block: dict) -> list:
    """Lift each block_definitions[] entry's raw def_entities[] (native
    records, same shape as graph_result['entities']) through
    _entity_from_native so they carry the same normalized IR entity shape
    ($defs.entity, schemas/dwg_graph_ir.v1.schema.json) as top-level
    entities[] -- dxf_name/geometry/bbox/source, not raw native fields.
    New native output already carries owner_handle (the block definition's own
    BTR handle) and space ("block"). For older collectors, membership in the
    enclosing block_definition supplies those two authoritative defaults."""
    out = []
    for raw_bd in raw_block_defs or []:
        bd = dict(raw_bd)
        raw_def_entities = bd.get("def_entities")
        if isinstance(raw_def_entities, list) and raw_def_entities:
            owner_handle = str(bd.get("handle", "") or "")
            normalized_entities = []
            for raw_entity in raw_def_entities:
                owned = dict(raw_entity)
                # Membership in this block_definition is itself authoritative
                # owner context. Preserve an explicit native owner/space, but
                # fill fields omitted by older native collectors.
                owned.setdefault("owner_handle", owner_handle)
                owned.setdefault("space", "block")
                normalized_entities.append(
                    _entity_from_native(owned, source_block))
            bd["def_entities"] = normalized_entities
            assign_stable_entity_identity(bd["def_entities"])
        out.append(bd)
    return out


def build_ir_from_database_graph(graph_result: dict, source_meta: dict) -> dict:
    """Normalize a native ``inspect.database.graph`` result into dwg_graph_ir.v1.

    Args:
        graph_result: the ``result`` object of the native job result JSON
            (keys: modelspace_entities, entities[], database, symbol_tables,
            block_table_records, block_definitions, layouts, xrefs,
            dictionaries, xrecords, coverage).
        source_meta: provenance (dwg_path, original_path, byte_size, sha256, ...).

    Returns:
        dict conforming to ariadne.dwg_graph_ir.v1 at coverage_level
        "native_full". Truth gate (entity_count == len(entities)) holds by
        construction; native coverage flags are carried into diagnostics.coverage.
    """
    graph_result = graph_result or {}
    source_meta = source_meta or {}
    extractor = source_meta.get("extractor") or "native_objectarx"
    engine_tier = source_meta.get("engine_tier") or "native_arx"
    route = source_meta.get("route") or "dwg_truth_autocad"
    source_block = {"extractor": extractor, "engine_tier": engine_tier, "route": route}

    raw_entities = graph_result.get("entities") or []
    entities = [_entity_from_native(e, source_block) for e in raw_entities]
    assign_stable_entity_identity(entities)

    entity_count = len(entities)
    # entities[] holds model space PLUS every non-Model layout's paper space (the
    # native inspect.database.graph splices them in), so the realized array length is
    # modelspace_entities + paperspace_entities -- NOT modelspace_entities alone.
    # Comparing the realized length against the model-space count only would flag a
    # false mismatch on every drawing that has any paper-space geometry.
    asserted_model = graph_result.get("modelspace_entities")
    asserted_paper = graph_result.get("paperspace_entities") or 0
    asserted = (asserted_model + asserted_paper) if asserted_model is not None else None
    entities_by_type: dict[str, int] = {}
    proxy_undecoded = 0
    for ent in entities:
        dxf = ent.get("dxf_name", "") or ""
        entities_by_type[dxf] = entities_by_type.get(dxf, 0) + 1
        if not ent["source"].get("decoded", True):
            proxy_undecoded += 1

    warnings: list[str] = []
    errors: list[str] = []
    if asserted is not None and asserted != entity_count:
        warnings.append(
            f"native modelspace+paperspace entities {asserted} != realized {entity_count}")

    native_cov = graph_result.get("coverage") or {}
    sections_present = list(native_cov.get("sections_present") or [])
    if "entities" not in sections_present:
        sections_present = ["entities"] + sections_present
    section_status = {k: v for k, v in native_cov.items() if isinstance(v, str)}

    def _mark_present(name: str, status: str = "implemented") -> None:
        if name not in sections_present:
            sections_present.append(name)
        section_status.setdefault(name, status)

    # carry the native rich sections straight through (schema is additive).
    symbol_tables = graph_result.get("symbol_tables") or {}
    if "layers" not in symbol_tables:
        symbol_tables = {**symbol_tables, "layers": []}

    block_definitions = _normalize_block_definitions(
        graph_result.get("block_definitions"), source_block)

    # block_references is a convenience index over every normalized INSERT,
    # including INSERTs owned by nested block definitions. Handles are global
    # within one DWG, so de-duplicate a collector that supplies both inlined and
    # flat copies. Owner_handle preserves the immediate-owner graph edge.
    projection_entities = list(entities)
    for block_definition in block_definitions:
        nested = block_definition.get("def_entities")
        if isinstance(nested, list):
            projection_entities.extend(nested)

    block_references = []
    projected_handles = set()
    for ent in projection_entities:
        if ent.get("dxf_name") == "INSERT":
            handle = ent.get("handle", "")
            if handle and handle in projected_handles:
                continue
            if handle:
                projected_handles.add(handle)
            g = ent.get("geometry", {})
            projection = {
                "handle": handle,
                "block_name": g.get("block_name", ""),
                "block_record_handle": g.get(
                    "block_record_handle", ent.get("block_record_handle", "")),
                "owner_handle": ent.get("owner_handle", ""),
                "space": ent.get("space", "model"),
                "layer": ent.get("layer", ""),
                "insertion_point": g.get("position", [0.0, 0.0, 0.0]),
                "scale": g.get("scale", [1.0, 1.0, 1.0]),
                "rotation": g.get("rotation", 0.0),
            }
            for key in (
                    "normal", "attributes", "definition_to_owner_transform",
                    "transform_convention", "instance_semantics"):
                if key in g:
                    projection[key] = g[key]
            if "xclip" in ent:
                projection["xclip"] = ent["xclip"]
            block_references.append(projection)
        if ent.get("xdata"):
            _mark_present("xdata")
        if ent.get("extension_dictionary_handle"):
            _mark_present("extension_dictionaries")
        if ent.get("dxf_name") == "HATCH" and ent.get("geometry", {}).get("loops"):
            _mark_present("hatch_loops")

    if graph_result.get("extension_dictionaries") is not None:
        _mark_present("extension_dictionaries")
    if graph_result.get("xrecords") is not None:
        # Existing M02 native collectors emitted top-level xrecord shells. M03
        # collectors can add decoded resbufs; either way the section is present.
        _mark_present("xrecords", section_status.get("xrecords", "implemented"))

    diagnostics = {
        "entity_count": entity_count,
        "count_scope": _derive_count_scope(entities),
        "realized_entity_count": entity_count,
        "entities_by_type": entities_by_type,
        "warnings": warnings,
        "errors": errors,
        "coverage": {
            "modelspace_count_from_native": asserted_model,
            "paperspace_count_from_native": asserted_paper,
            "realized_entity_count": entity_count,
            "match": (asserted is None) or (asserted == entity_count),
            "sections_present": sections_present,
            "sections_skipped": list(native_cov.get("sections_skipped") or []),
            "section_status": section_status,
            "counts": native_cov.get("counts", {}),
            "proxy_or_undecoded_count": proxy_undecoded,
            "incomplete_entities": list(native_cov.get("incomplete_entities") or []),
        },
        "engines": [
            {"extractor": extractor, "engine_tier": engine_tier,
             "entity_count": entity_count},
        ],
    }

    source = _build_source(source_meta, {}, extractor, engine_tier)

    ir = {
        "schema": IR_SCHEMA_ID,
        "ir_version": IR_PRODUCER_VERSION,
        "coverage_level": "native_full",
        "source": source,
        "database": graph_result.get("database") or {"header_vars": {}},
        "symbol_tables": symbol_tables,
        "block_definitions": block_definitions,
        "block_references": block_references,
        "xrefs": graph_result.get("xrefs") or [],
        "dictionaries": graph_result.get("dictionaries") or [],
        "extension_dictionaries": graph_result.get("extension_dictionaries") or [],
        "xrecords": graph_result.get("xrecords") or [],
        "layouts": graph_result.get("layouts") or [],
        "entities": entities,
        "diagnostics": diagnostics,
    }
    if "producer_profile" in graph_result:
        ir["producer_profile"] = graph_result["producer_profile"]
    if "profile_version" in graph_result:
        # Raw native key is profile_version. The normalized IR intentionally has
        # one name only; do not leak a second profile_version alias.
        ir["producer_profile_version"] = graph_result["profile_version"]
    if "numeric_contract" in graph_result:
        ir["numeric_contract"] = graph_result["numeric_contract"]

    btr = graph_result.get("block_table_records")
    if btr is not None:
        ir["symbol_tables"]["block_table_records"] = btr
    # F-C1-1 fix: the native rich sections above (database, symbol_tables,
    # block_definitions headers) are carried straight from graph_result and may
    # hold object-form points; normalize them to point2/point3 arrays before the
    # IR leaves the builder so the emitted IR conforms to dwg_graph_ir.v1.
    _coerce_rich_section_points(ir)
    return apply_stable_entity_identity(ir)


def load_native_graph_result(path) -> dict:
    """Load a native job result JSON and return its ``result`` object (BOM-tolerant)."""
    doc = json.loads(Path(path).read_text(encoding="utf-8-sig"))
    return doc.get("result", doc)


# --- IO ------------------------------------------------------------------------

def load_ir(path) -> dict:
    """Load an IR JSON document (BOM-tolerant)."""
    return json.loads(Path(path).read_text(encoding="utf-8-sig"))


def write_ir(ir: dict, path, *, enforce_schema: bool = True) -> str:
    """Write an IR JSON document (UTF-8, pretty). Returns the path written.

    Conformance gate (F-C1-1 fix): when ``enforce_schema`` is true and ``ir``
    carries the dwg_graph_ir.v1 schema tag, the IR is validated against the
    schema of record and a non-conformant IR raises ``IRConformanceError``
    BEFORE any bytes are written -- a document that CLAIMS the schema must
    satisfy it, so a serialization regression can never again persist silently.
    Pass ``enforce_schema=False`` only to write a deliberately partial or
    non-tagged document.
    """
    if enforce_schema and isinstance(ir, dict) and ir.get("schema") == IR_SCHEMA_ID:
        assert_ir_conforms(ir)
    p = Path(path)
    p.parent.mkdir(parents=True, exist_ok=True)
    p.write_text(json.dumps(ir, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    return str(p)


# --- fixtures / validation helpers --------------------------------------------

def make_fixture_ir() -> dict:
    """Return a small, valid golden IR (used by the skeleton/tests).

    Three entities (a LINE, a CIRCLE, an INSERT) across two layers. Counts are
    internally consistent so the truth gate and the summary cross-check pass.
    """
    fake_extract = {
        "schema": "ariadne.dwg_geometry_extract.v1",
        "route": "dwg_truth_autocad",
        "extractor": "fixture_synthetic",
        "status": "ok",
        "source": {"dwg_name": "fixture.dwg", "format": "dwg"},
        "summary": {
            "modelspace_count": 3,
            "entities_by_type": {"LINE": 1, "CIRCLE": 1, "INSERT": 1},
        },
        "entities": [
            {
                "handle": "2A7", "object_id": "id-1", "type": "LINE", "layer": "0",
                "geometry": {
                    "kind": "line",
                    "start": {"x": 0.0, "y": 0.0, "z": 0.0},
                    "end": {"x": 10.0, "y": 5.0, "z": 0.0},
                },
            },
            {
                "handle": "2A8", "object_id": "id-2", "type": "CIRCLE", "layer": "WALLS",
                "geometry": {
                    "kind": "circle",
                    "center": {"x": 5.0, "y": 5.0, "z": 0.0},
                    "radius": 2.5,
                },
            },
            {
                "handle": "2A9", "object_id": "id-3", "type": "INSERT", "layer": "WALLS",
                "geometry": {
                    "kind": "block_reference",
                    "position": {"x": 1.0, "y": 2.0, "z": 0.0},
                    "block_name": "DOOR",
                },
            },
        ],
    }
    return build_ir_from_extract(
        fake_extract,
        summary=None,
        source_meta={
            "extractor": "fixture_synthetic",
            "engine_tier": "accoreconsole_lisp",
            "route": "dwg_truth_autocad",
            "dwg_path": "staging/golden/fixture/fixture.dwg",
            "byte_size": 0,
        },
    )


# --- structural-fallback point-shape defect detection (F-C1-1 hardening) ------
#
# The jsonschema branch above catches an un-normalized {x,y(,z)} point object
# via the schema's point2/point3 array typing. The structural fallback has no
# schema to consult, so it needs its own (bounded) detector for the exact two
# F-C1-1 defect shapes an adversarial review PROVED it silently accepted:
# a dict-form geometry point, and a dict-form rich-section point (viewport /
# block-table-record / block-definition origin).

_VIEWPORT_POINT_KEYS = (
    "center", "view_direction", "view_target",
    "lower_left", "upper_right", "target", "origin",
)


def _is_point_shape_dict(value) -> bool:
    """True when ``value`` is an un-normalized {x,y(,z)} point object -- the
    IR schema requires a point2/point3 ARRAY for every such field."""
    if not isinstance(value, dict):
        return False
    keys = set(value.keys())
    return keys <= {"x", "y", "z"} and "x" in keys and "y" in keys


def _find_point_shape_defects(value, path: str = "") -> list[str]:
    """Recursively walk ``value`` (a geometry payload) and return the dotted
    key paths of any un-normalized point-shape dict found -- including one
    nested inside a list (e.g. a list of un-normalized vertex points)."""
    found: list[str] = []
    if _is_point_shape_dict(value):
        found.append(path or "<root>")
        return found
    if isinstance(value, dict):
        for k, v in value.items():
            found.extend(_find_point_shape_defects(v, f"{path}.{k}" if path else k))
    elif isinstance(value, (list, tuple)):
        for i, v in enumerate(value):
            found.extend(_find_point_shape_defects(v, f"{path}[{i}]"))
    return found


def _explicit_finite_point3(value):
    """Return a strict point3 tuple for structural contract checks."""
    if not isinstance(value, (list, tuple)) or len(value) != 3:
        return None
    point = tuple(_to_number(component) for component in value)
    if any(component is None or not math.isfinite(component) for component in point):
        return None
    return point


def _e212_profile_semantic_errors(ir: dict) -> list[str]:
    """Cross-field checks draft-07 cannot express (no standard ``$data``).

    The profile duplicates INSERT targets for v1 compatibility, and it carries
    independent native member counts for polylines and block definitions. These
    values are truth receipts, not hints: every duplicate/count must agree with
    the realized normalized payload or conformance fails closed.
    """
    if ir.get("producer_profile") != E212_NATIVE_SCENE_PROFILE:
        return []

    errors = []
    top_entities = list(ir.get("entities") or [])
    entities = list(top_entities)
    coverage = (ir.get("diagnostics") or {}).get("coverage") or {}
    actual_model_count = sum(
        1 for entity in top_entities
        if isinstance(entity, dict) and entity.get("space") == "model")
    actual_paper_count = sum(
        1 for entity in top_entities
        if isinstance(entity, dict) and entity.get("space") == "paper")
    for key, actual in (
            ("modelspace_count_from_native", actual_model_count),
            ("paperspace_count_from_native", actual_paper_count)):
        if coverage.get(key) != actual:
            errors.append(
                "%s mismatch: %r != realized %r"
                % (key, coverage.get(key), actual))
    diagnostics = ir.get("diagnostics") or {}
    if diagnostics.get("entity_count") != len(top_entities):
        errors.append(
            "diagnostics.entity_count mismatch: %r != len(entities) %r"
            % (diagnostics.get("entity_count"), len(top_entities)))
    if diagnostics.get("realized_entity_count") != len(top_entities):
        errors.append(
            "diagnostics.realized_entity_count mismatch: %r != len(entities) %r"
            % (diagnostics.get("realized_entity_count"), len(top_entities)))
    if coverage.get("realized_entity_count") != len(top_entities):
        errors.append(
            "diagnostics.coverage.realized_entity_count mismatch: %r != len(entities) %r"
            % (coverage.get("realized_entity_count"), len(top_entities)))

    actual_by_type = {}
    for entity in top_entities:
        if not isinstance(entity, dict):
            continue
        dxf_name = entity.get("dxf_name")
        actual_by_type[dxf_name] = actual_by_type.get(dxf_name, 0) + 1
    if diagnostics.get("entities_by_type") != actual_by_type:
        errors.append(
            "diagnostics.entities_by_type mismatch: %r != realized %r"
            % (diagnostics.get("entities_by_type"), actual_by_type))

    layouts = ir.get("layouts")
    model_layout_count = (
        sum(
            1 for layout in layouts
            if isinstance(layout, dict) and layout.get("name") == "Model"
        )
        if isinstance(layouts, list) else 0
    )
    if model_layout_count != 1:
        errors.append(
            "layouts must contain exactly one Model row: found %r"
            % model_layout_count)

    for definition in ir.get("block_definitions") or []:
        if not isinstance(definition, dict):
            continue
        nested = definition.get("def_entities")
        if isinstance(nested, list):
            entities.extend(nested)
            if definition.get("entity_count") != len(nested):
                errors.append(
                    "block definition %r entity_count mismatch: %r != len(def_entities) %r"
                    % (definition.get("handle"), definition.get("entity_count"), len(nested)))

    for entity in entities:
        if not isinstance(entity, dict):
            continue
        geometry = entity.get("geometry")
        if not isinstance(geometry, dict):
            continue
        if geometry.get("kind") == "block_reference":
            top_target = entity.get("block_record_handle")
            geometry_target = geometry.get("block_record_handle")
            if top_target != geometry_target:
                errors.append(
                    "entity %r INSERT block_record_handle mismatch: top-level %r != geometry %r"
                    % (entity.get("handle"), top_target, geometry_target))
        if (entity.get("dxf_name") == "LWPOLYLINE"
                or entity.get("class") == "AcDb2dPolyline"):
            vertices = geometry.get("vertices")
            if isinstance(vertices, list) and geometry.get("vertex_count") != len(vertices):
                errors.append(
                    "entity %r vertex_count mismatch: %r != len(vertices) %r"
                    % (entity.get("handle"), geometry.get("vertex_count"), len(vertices)))
    return errors


_FAST_SCHEMA_CHECKS: dict = {}


def _fast_schema_accepts(schema_path: Path, schema: dict, ir: dict) -> bool:
    try:
        import fastjsonschema  # type: ignore
    except ImportError:
        return False
    check = _FAST_SCHEMA_CHECKS.get(schema_path)
    if check is None:
        check = fastjsonschema.compile(schema, use_default=False)
        _FAST_SCHEMA_CHECKS[schema_path] = check
    try:
        check(ir)
    except fastjsonschema.JsonSchemaException:
        return False
    return True


def _validate_ir(ir: dict):
    """Validate an IR dict against the schema if jsonschema is importable.

    Returns (ok: bool, method: str, errors: list[str]). Falls back to structural
    checks (required keys + truth gate + point-shape defect scan) when
    jsonschema is unavailable.
    """
    schema_path = Path(__file__).resolve().parent.parent / "schemas" / "dwg_graph_ir.v1.schema.json"
    errors: list[str] = []
    try:
        import jsonschema  # type: ignore
        schema = json.loads(schema_path.read_text(encoding="utf-8-sig"))
        if not _fast_schema_accepts(schema_path, schema, ir):
            validator = jsonschema.Draft7Validator(schema)
            errors = [
                f"{'/'.join(str(p) for p in e.path)}: {e.message}"
                for e in sorted(validator.iter_errors(ir), key=lambda e: list(e.path))
            ]
        errors.extend(_e212_profile_semantic_errors(ir))
        return (len(errors) == 0, "jsonschema", errors[:20])
    except ImportError:
        # The legacy fallback is intentionally shallow. It cannot validate the
        # closed E212 matrices, planes, instance semantics, or receipt union, so
        # accepting that profile here would be fake conformance.
        if ir.get("producer_profile") == E212_NATIVE_SCENE_PROFILE:
            return (
                False,
                "structural",
                ["E212 profile requires jsonschema; structural fallback is insufficient"],
            )
        # structural fallback for legacy/unprofiled IR only
        for key in ("schema", "source", "database", "symbol_tables", "entities", "diagnostics"):
            if key not in ir:
                errors.append(f"missing top-level key: {key}")
        if ir.get("schema") != IR_SCHEMA_ID:
            errors.append(f"schema const mismatch: {ir.get('schema')!r}")
        if "layers" not in (ir.get("symbol_tables") or {}):
            errors.append("symbol_tables.layers missing")
        diag = ir.get("diagnostics") or {}
        if diag.get("entity_count") != len(ir.get("entities") or []):
            errors.append("truth gate: diagnostics.entity_count != len(entities)")
        for i, ent in enumerate(ir.get("entities") or []):
            if not isinstance(ent, dict):
                continue
            for rk in ("handle", "class", "dxf_name", "owner_handle", "space",
                       "layer", "bbox", "geometry", "source"):
                if rk not in ent:
                    errors.append(f"entity {ent.get('handle')!r} missing required field {rk}")
                    break
            # F-C1-1 defect A: an entity geometry point surviving as a dict
            # (e.g. {"x":0,"y":0,"z":0}) instead of the schema's point3/point2
            # array -- jsonschema catches this by typing; this is the fallback
            # equivalent.
            geom = ent.get("geometry")
            if isinstance(geom, dict):
                for key_path in _find_point_shape_defects(geom):
                    errors.append(
                        f"entity[{i}] geometry.{key_path} is an un-normalized "
                        "point object (expected a point array)")
                if geom.get("kind") in ("ray", "xline"):
                    base_point = _explicit_finite_point3(geom.get("base_point"))
                    unit_dir = _explicit_finite_point3(geom.get("unit_dir"))
                    if base_point is None or unit_dir is None or not any(unit_dir):
                        errors.append(
                            f"entity[{i}] geometry kind {geom.get('kind')!r} requires "
                            "explicit finite base_point and non-zero unit_dir point3 values")
        # F-C1-1 defect A, rich-section variants: symbol_tables.viewports[]
        # center/view_direction/etc, block_table_records[].origin, and
        # block_definitions[].origin surviving as dicts instead of arrays.
        for vp in (ir.get("symbol_tables") or {}).get("viewports") or []:
            if not isinstance(vp, dict):
                continue
            for key in _VIEWPORT_POINT_KEYS:
                if isinstance(vp.get(key), dict):
                    errors.append(
                        f"symbol_tables.viewports[].{key} is an object, "
                        "expected a point array")
        for btr in (ir.get("symbol_tables") or {}).get("block_table_records") or []:
            if isinstance(btr, dict) and isinstance(btr.get("origin"), dict):
                errors.append(
                    "symbol_tables.block_table_records[].origin is an "
                    "object, expected a point array")
        for bd in ir.get("block_definitions") or []:
            if isinstance(bd, dict) and isinstance(bd.get("origin"), dict):
                errors.append(
                    "block_definitions[].origin is an object, expected a point array")
        errors.extend(_e212_profile_semantic_errors(ir))
        return (len(errors) == 0, "structural", errors[:20])


class IRConformanceError(ValueError):
    """Raised by the conformance gate when a dwg_graph_ir.v1-tagged IR does not
    satisfy the schema of record."""


def validate_ir(ir: dict):
    """Public wrapper over the schema/structural validator.

    Returns ``(ok: bool, method: str, errors: list[str])`` -- ``method`` is
    ``"jsonschema"`` when the library is importable (the machine has 4.26.0),
    else ``"structural"``. This is the reusable core of the conformance gate
    (the same battery the C1 machine-validation harness ran).
    """
    return _validate_ir(ir)


def assert_ir_conforms(ir: dict) -> bool:
    """Hard conformance gate: raise ``IRConformanceError`` if ``ir`` does not
    conform to dwg_graph_ir.v1. Returns True on success (it never returns
    False -- it raises), so it reads as an assertion at call sites (write_ir)."""
    ok, method, errors = _validate_ir(ir)
    if not ok:
        raise IRConformanceError(
            "dwg_graph_ir.v1 conformance FAILED (%s); %d error(s): %s"
            % (method, len(errors), "; ".join(errors[:8])))
    return True


# --- self-demo -----------------------------------------------------------------

def _selftest() -> int:
    """Build an IR from a tiny inline fake extract, validate, print a report."""
    ir = make_fixture_ir()
    entity_count = ir["diagnostics"]["entity_count"]
    realized = len(ir["entities"])
    coverage = ir["diagnostics"]["coverage"]

    ok, method, errors = _validate_ir(ir)

    # spot-check the LINE bbox came out right (computed from start/end)
    line = next(e for e in ir["entities"] if e["dxf_name"] == "LINE")
    line_bbox = line["bbox"]
    # spot-check the CIRCLE bbox expanded by radius
    circ = next(e for e in ir["entities"] if e["dxf_name"] == "CIRCLE")
    circ_bbox = circ["bbox"]

    print("== ir_builder self-demo ==")
    print(f"schema                : {ir['schema']}")
    print(f"entity_count          : {entity_count}")
    print(f"realized len(entities): {realized}")
    print(f"truth gate match      : {entity_count == realized}")
    print(f"summary cross-check   : match={coverage['match']} "
          f"(summary={coverage['modelspace_count_from_summary']})")
    print(f"entities_by_type      : {ir['diagnostics']['entities_by_type']}")
    print(f"layers                : {[l['name'] for l in ir['symbol_tables']['layers']]}")
    print(f"LINE bbox             : {line_bbox}")
    print(f"CIRCLE bbox (r=2.5)   : {circ_bbox}")
    print(f"validation method     : {method}")
    print(f"validation ok         : {ok}")
    if errors:
        print("validation errors:")
        for e in errors:
            print(f"  - {e}")

    truth_ok = (entity_count == realized == 3) and coverage["match"] is True
    # LINE bbox = [0,0,0,10,5,0]; CIRCLE bbox = [2.5,2.5,0,7.5,7.5,0]
    bbox_ok = (line_bbox == [0.0, 0.0, 0.0, 10.0, 5.0, 0.0]
               and circ_bbox == [2.5, 2.5, 0.0, 7.5, 7.5, 0.0])
    print(f"bbox spot-check ok    : {bbox_ok}")

    passed = ok and truth_ok and bbox_ok
    print(f"RESULT                : {'PASS' if passed else 'FAIL'}")
    return 0 if passed else 1


if __name__ == "__main__":
    raise SystemExit(_selftest())
