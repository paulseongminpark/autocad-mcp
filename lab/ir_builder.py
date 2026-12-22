#!/usr/bin/env python
"""Lane B3 — DWG Graph IR builder (CAD OS Layer, Phase 2).

Normalize a ``dwg_geometry_extract.v1`` payload (the output of the
``dwg_truth_autocad`` router route: a flat list of entities shaped
``{handle, object_id, type, layer, geometry}`` plus ``summary.modelspace_count``)
into the engine-neutral ``autocad_mcp.dwg_graph_ir.v1`` graph IR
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

from places import ROOT

try:
    from full_roundtrip_capstone import VPORT_MANAGED_FIELDS
except Exception:  # pragma: no cover - local fallback keeps the builder standalone
    VPORT_MANAGED_FIELDS = ("center", "height", "width")

IR_SCHEMA_ID = "autocad_mcp.dwg_graph_ir.v1"
IR_PRODUCER_VERSION = "1.1.0"
E212_NATIVE_SCENE_PROFILE = "autocad_mcp.dwg_graph_ir.e212_native_scene_v2"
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
        dict conforming to autocad_mcp.dwg_graph_ir.v1. The truth gate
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


# --- IO ------------------------------------------------------------------------

def load_ir(path) -> dict:
    """Load an IR JSON document (BOM-tolerant)."""
    return json.loads(Path(path).read_text(encoding="utf-8-sig"))


def write_ir(ir: dict, path, *, enforce_schema: bool = True) -> str:
    """Write an IR JSON document (UTF-8). Returns the path written.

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
    p.write_text(json.dumps(ir, ensure_ascii=False) + "\n", encoding="utf-8")
    return str(p)


# --- fixtures / validation helpers --------------------------------------------

def make_fixture_ir() -> dict:
    """Return a small, valid golden IR (used by the skeleton/tests).

    Three entities (a LINE, a CIRCLE, an INSERT) across two layers. Counts are
    internally consistent so the truth gate and the summary cross-check pass.
    """
    fake_extract = {
        "schema": "autocad_mcp.dwg_geometry_extract.v1",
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
    schema_path = ROOT / "schemas" / "dwg_graph_ir.v1.schema.json"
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
