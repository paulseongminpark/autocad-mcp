#!/usr/bin/env python3
from __future__ import annotations

import argparse
import itertools
import json
import math
import sys
from collections import Counter
from dataclasses import dataclass, field
from pathlib import Path

import ezdxf
from ezdxf.document import Drawing
from ezdxf.enums import TextHAlign
from ezdxf.lldxf.const import (ATTRIB_CONST, ATTRIB_INVISIBLE, ATTRIB_IS_PRESET, ATTRIB_VERIFY,
                               DIM_BLOCK_EXCLUSIVE, DIM_ORDINATE_TYPE)
from ezdxf.entities.dimstyle import DIM_ARROW_HEAD_ATTRIBS
from ezdxf.entities.mleader import LeaderData, LeaderLine
from ezdxf.math import Vec3, open_uniform_knot_vector
from ezdxf.render.arrows import ARROWS
from ezdxf.render.mleader import TextAlignment

import hatch_dxf
import mline_dxf
from patch_ops import mlines
from patch_ops.blocks import paper_owners
import clip_dxf

DEFAULT_DXFVERSION = "AC1027"
STANDARD = "Standard"
_DEPENDENT = 16 | 32
_ATTACHED, _OVERLAID = 4, 4 | 8

_UNREBUILDABLE = {
    "solid3d": "acis_binary_not_in_ir",
    "region": "acis_binary_not_in_ir",
    "surface": "acis_binary_not_in_ir",
    "nurbsurface": "acis_binary_not_in_ir",
    "body": "acis_binary_not_in_ir",
    "ole2frame": "embedded_compound_document_needed",
    "rasterimage": "external_raster_file_needed",
    "image": "external_raster_file_needed",
    "viewport": "layout_viewport_not_rebuilt",
    "polygon_mesh": "not_implemented",
    "poly_face_mesh": "not_implemented",
    "proxy": "proxy_graphics_only",
    "unsupported": "kind_not_decoded_by_extractor",
}


@dataclass
class BuildReport:
    added: Counter = field(default_factory=Counter)
    skipped: Counter = field(default_factory=Counter)
    errors: Counter = field(default_factory=Counter)

    @property
    def total_added(self) -> int:
        return sum(v for k, v in self.added.items() if k in SUPPORTED_KINDS)

    @property
    def total_skipped(self) -> int:
        return sum(self.skipped.values())

    @property
    def total_errors(self) -> int:
        return sum(self.errors.values())

    def to_dict(self) -> dict:
        return {
            "added": dict(self.added),
            "skipped": dict(self.skipped),
            "errors": dict(self.errors),
            "total_added": self.total_added,
            "total_skipped": self.total_skipped,
            "total_errors": self.total_errors,
        }


@dataclass
class _Ctx:
    doc: Drawing
    report: BuildReport
    dim_style_ref: str = STANDARD
    inline_block_dims: bool = False
    block_defs: dict = field(default_factory=dict)
    papers: dict = field(default_factory=dict)
    drawn: dict = field(default_factory=dict)
    ties: list = field(default_factory=list)


def _num(value, default=None):
    if isinstance(value, bool) or value is None:
        return default
    try:
        out = float(value)
    except (TypeError, ValueError):
        return default
    return out if math.isfinite(out) else default


def _p3(value, default=(0.0, 0.0, 0.0)):
    if isinstance(value, dict):
        return (_num(value.get("x"), 0.0), _num(value.get("y"), 0.0),
                _num(value.get("z"), 0.0))
    if isinstance(value, (list, tuple)) and len(value) >= 2:
        return (_num(value[0], 0.0), _num(value[1], 0.0),
                _num(value[2], 0.0) if len(value) > 2 else 0.0)
    return default


def _explicit_p3(value):
    if not isinstance(value, (list, tuple)) or len(value) != 3:
        return None
    point = tuple(_num(component) for component in value)
    return None if any(component is None for component in point) else point


def _p2(value, default=(0.0, 0.0)):
    p = _p3(value, None)
    return default if p is None else (p[0], p[1])


def _deg(radians, default=0.0):
    r = _num(radians, None)
    return default if r is None else math.degrees(r)


def _vertex_points(geom):
    return [_p3(v.get("point") if isinstance(v, dict) else v)
            for v in geom.get("vertices") or []]


def _normal(geom):
    normal = _p3(geom.get("normal"))
    return normal if any(normal) else (0.0, 0.0, 1.0)


def _in_plane(geom, *points):
    return [*ezdxf.math.OCS(_normal(geom)).points_from_wcs(Vec3(_p3(p)) for p in points)]


def _plane_vertices(geom):
    points = _in_plane(geom, *_vertex_points(geom))
    return [(point, *(_num(v.get(key), 0.0) if isinstance(v, dict) else 0.0
                      for key in ("start_width", "end_width", "bulge")))
            for point, v in zip(points, geom.get("vertices") or [])]


def _of_an_xref(rec) -> bool:
    return isinstance(rec, dict) and "|" in str(rec.get("name") or "")


def _of_this_drawing(ir: dict, report: BuildReport) -> dict:
    def own(records, table):
        records = records or []
        kept = [r for r in records if not _of_an_xref(r)]
        if len(kept) < len(records):
            report.skipped[f"{table}:comes_with_the_xref"] += len(records) - len(kept)
        return kept

    tables = ir.get("symbol_tables") or {}
    return {**ir,
            "symbol_tables": {**tables, **{name: own(tables.get(name), name) for name in
                                           ("text_styles", "dim_styles")}},
            "block_definitions": own(ir.get("block_definitions"), "block_definitions")}


def _inserted_blocks(ir: dict) -> set:
    entities = [*(ir.get("entities") or []),
                *(e for b in ir.get("block_definitions") or [] if isinstance(b, dict)
                  for e in b.get("def_entities") or [])]
    return {str((e.get("geometry") or {}).get("block_name") or "").casefold()
            for e in entities if isinstance(e, dict)}


def _build_xrefs(doc: Drawing, ir: dict, report: BuildReport) -> None:
    inserted = _inserted_blocks(ir)
    for rec in ir.get("xrefs") or []:
        name, path = str(rec.get("name") or ""), str(rec.get("path") or "")
        if name.casefold() not in inserted:
            report.skipped["xref:not_inserted_in_this_drawing"] += 1
            continue
        try:
            doc.add_xref_def(path, name,
                             flags=_OVERLAID if rec.get("is_overlay") else _ATTACHED)
            report.added["table:xref"] += 1
            if rec.get("status") == "unloaded":
                report.skipped["xref:unloaded_state_not_kept"] += 1
        except Exception as ex:
            report.errors[f"xref:{type(ex).__name__}:{str(ex)[:40]}"] += 1


def _layer_attribs(rec: dict) -> dict:
    attrs: dict = {}
    ci = rec.get("color_index")
    if isinstance(ci, int) and -256 <= ci <= 256 and ci != 0:
        attrs["color"] = abs(ci)
    lw = rec.get("lineweight")
    if isinstance(lw, int):
        attrs["lineweight"] = lw
    if rec.get("plottable") is False:
        attrs["plot"] = 0
    return attrs


def _build_layers(doc: Drawing, ir: dict, report: BuildReport) -> None:
    records = (ir.get("symbol_tables") or {}).get("layers") or []
    named = set()
    for name, rec in _records(doc.layers, "layer", records, report):
        named.add(doc.layers.key(name))
        try:
            if name not in doc.layers:
                layer = doc.layers.add(name, **_layer_attribs(rec))
            else:
                layer = doc.layers.get(name)
                layer.dxf.discard("plot")
                for key, value in _layer_attribs(rec).items():
                    layer.dxf.set(key, value)
        except Exception as ex:
            report.errors[f"layer:{type(ex).__name__}:{str(ex)[:40]}"] += 1
            continue
        report.added["table:layer"] += 1
        if _of_an_xref(rec):
            layer.dxf.flags |= _DEPENDENT
        linetype = str(rec.get("linetype") or "")
        if linetype and linetype in doc.linetypes:
            layer.dxf.linetype = linetype
        if rec.get("frozen"):
            layer.freeze()
        if rec.get("locked"):
            layer.lock()
        if rec.get("off"):
            layer.off()
    if named and "defpoints" not in named and "defpoints" in doc.layers:
        doc.layers.discard("defpoints")
        report.added["table:layer_pruned"] += 1


def _build_linetypes(doc: Drawing, ir: dict, report: BuildReport) -> None:
    records = (ir.get("symbol_tables") or {}).get("linetypes")
    for name, rec in _records(doc.linetypes, "linetype", records, report):
        if name in doc.linetypes:
            continue
        dashes = [_num(d, 0.0) for d in rec.get("dash_lengths") or []]
        total = _num(rec.get("pattern_length"), sum(abs(d) for d in dashes))
        try:
            if dashes:
                doc.linetypes.add(name, pattern=[total] + dashes,
                                  description=str(rec.get("description") or ""))
            else:
                doc.linetypes.add(name, pattern=[0.0],
                                  description=str(rec.get("description") or ""))
            if _of_an_xref(rec):
                doc.linetypes.get(name).dxf.flags |= _DEPENDENT
            report.added["table:linetype"] += 1
        except Exception as ex:
            report.errors[f"linetype:{type(ex).__name__}:{str(ex)[:40]}"] += 1


def _text_style_attribs(rec: dict) -> dict:
    attrs: dict = {}
    font = str(rec.get("font_file") or "")
    if font:
        attrs["font"] = font
    big = str(rec.get("big_font_file") or "")
    if big:
        attrs["bigfont"] = big
    height = _num(rec.get("height"))
    if height is not None:
        attrs["height"] = height
    width = _num(rec.get("width_factor"))
    if width:
        attrs["width"] = width
    oblique = _num(rec.get("oblique_angle"))
    if oblique is not None:
        attrs["oblique"] = math.degrees(oblique) if abs(oblique) <= math.pi else oblique
    return attrs


def _keep_typeface(style, rec: dict) -> None:
    if rec.get("typeface"):
        style.set_extended_font_data(
            str(rec["typeface"]), italic=bool(rec.get("italic")), bold=bool(rec.get("bold")))


def _build_shape_files(doc: Drawing, records, report: BuildReport) -> None:
    for rec in records:
        font_file = str(rec.get("font_file") or "")
        if not font_file:
            report.skipped["text_style:shape_record_without_font"] += 1
            continue
        try:
            if doc.styles.find_shx(font_file) is None:
                doc.styles.add_shx(font_file)
                report.added["table:shape_file"] += 1
        except Exception as ex:
            report.errors[f"shape_file:{type(ex).__name__}:{str(ex)[:40]}"] += 1


def _build_text_styles(doc: Drawing, ir: dict, report: BuildReport) -> None:
    records = [r for r in (ir.get("symbol_tables") or {}).get("text_styles") or []
               if isinstance(r, dict)]
    _build_shape_files(doc, [r for r in records if r.get("is_shape_file")], report)
    texts = [r for r in records if not r.get("is_shape_file")]
    for name, rec in _records(doc.styles, "text_style", texts, report):
        attrs = _text_style_attribs(rec)
        try:
            if name in doc.styles:
                style = doc.styles.get(name)
                for key, value in attrs.items():
                    style.dxf.set(key, value)
            else:
                style = doc.styles.add(name, font=attrs.pop("font", ""), dxfattribs=attrs)
            _keep_typeface(style, rec)
            report.added["table:text_style"] += 1
        except Exception as ex:
            report.errors[f"text_style:{type(ex).__name__}:{str(ex)[:40]}"] += 1


def _build_app_ids(doc: Drawing, ir: dict, report: BuildReport) -> None:
    tables = ir.get("symbol_tables") or {}
    for name, _ in _records(doc.appids, "app_id", tables.get("app_ids"), report):
        if name not in doc.appids:
            doc.appids.add(name)
            report.added["table:app_id"] += 1
    for table in ("ucs", "views"):
        if tables.get(table):
            report.skipped[f"table:{table}:not_rebuilt"] += len(tables[table])


def _build_dim_styles(doc: Drawing, ir: dict, report: BuildReport) -> str:
    ir_names = []
    records = (ir.get("symbol_tables") or {}).get("dim_styles")
    for name, rec in _records(doc.dimstyles, "dim_style", records, report):
        ir_names.append(name)
        try:
            style = doc.dimstyles.get(name) if name in doc.dimstyles \
                else doc.dimstyles.add(name)
            report.added["table:dim_style"] += 1
        except Exception as ex:
            report.errors[f"dim_style:{type(ex).__name__}:{str(ex)[:40]}"] += 1
            continue
        for key, value in _dimension_variables(rec).items():
            attr = str(key).lower()
            try:
                if style.dxf.is_supported(attr):
                    style.dxf.set(attr, value)
            except Exception:
                report.errors[f"dim_var:{attr}"] += 1
    dim_style_ref = ir_names[0] if ir_names else STANDARD
    if (ir_names and "standard" not in {n.casefold() for n in ir_names}
            and dim_style_ref != STANDARD):
        try:
            doc.dimstyles.discard(STANDARD)
            report.added["table:prune_dimstyle_std"] += 1
        except Exception:
            pass
    if dim_style_ref not in doc.dimstyles:
        dim_style_ref = STANDARD
    return dim_style_ref


def _records(table, kind: str, records, report: BuildReport):
    seen: dict = {}
    for rec in records or []:
        name = str(rec.get("name") or "").strip() if isinstance(rec, dict) else ""
        if not name:
            report.skipped[f"{kind}:unnamed_record"] += 1
            continue
        key = table.key(name)
        if key in seen:
            report.skipped[f"{kind}:{name[:40]}:same_name_as:{seen[key][:40]}"] += 1
            continue
        seen[key] = name
        if name in table and table.get(name).dxf.name != name:
            table.get(name).dxf.name = name
            report.added[f"table:{kind}_recased"] += 1
        yield name, rec


def _named(table, name, otherwise: str) -> str:
    return table.get(name).dxf.name if name and str(name) in table else otherwise


def _build_mline_styles(doc: Drawing, ir: dict, report: BuildReport) -> None:
    for rec in (ir.get("symbol_tables") or {}).get("mline_styles") or []:
        try:
            mline_dxf.add_style(doc, rec)
            report.added["table:mline_style"] += 1
            if any("true_color" in part or "fill_true_color" in part for part in [rec, *rec["elements"]]):
                report.skipped["mline_style:true_color_kept_as_index"] += 1
        except Exception as ex:
            report.errors[f"mline_style:{type(ex).__name__}:{str(ex)[:40]}"] += 1


def _ensure_layer(ctx: _Ctx, name: str) -> str:
    if name and name not in ctx.doc.layers:
        try:
            ctx.doc.layers.add(name)
            ctx.report.added["table:layer_implicit"] += 1
        except Exception:
            return name
    return name


def _dimension_variables(rec: dict) -> dict:
    values = dict(rec.get("dim_vars") or {k: v for k, v in rec.items() if k.startswith("dim")})
    if isinstance(values.get("dimdsep"), str):
        values["dimdsep"] = ord(values["dimdsep"][:1] or ".")
    if "dimjogang" in values:
        values["dimjogang"] = _deg(values["dimjogang"], 45.0)
    return values


def _point_at_own_arrows(doc: Drawing) -> None:
    for style in doc.dimstyles:
        for attr in DIM_ARROW_HEAD_ATTRIBS:
            name = style.dxf.get(attr)
            if name and ARROWS.is_acad_arrow(name) and name in doc.blocks:
                style.dxf.discard(attr)
                style.dxf.set(attr + "_handle", doc.blocks.get(name).block_record_handle)


def _entity_attribs(ctx: _Ctx, ent: dict) -> dict:
    attr: dict = {}
    layer = str(ent.get("layer") or "")
    if layer:
        attr["layer"] = _ensure_layer(ctx, layer)
    color = ent.get("color_index")
    if isinstance(color, int) and 0 <= color <= 256:
        attr["color"] = color
    true_color = ent.get("true_color")
    if isinstance(true_color, dict):
        rgb = tuple(true_color.get(k) for k in ("r", "g", "b"))
        if all(isinstance(c, int) and 0 <= c <= 255 for c in rgb):
            attr["true_color"] = ezdxf.colors.rgb2int(rgb)
    linetype = str(ent.get("linetype") or "")
    if linetype and linetype in ctx.doc.linetypes:
        attr["linetype"] = linetype
    lineweight = ent.get("lineweight")
    if isinstance(lineweight, int):
        attr["lineweight"] = lineweight
    if ent.get("visible") is False:
        attr["invisible"] = 1
    geom = ent.get("geometry") or {}
    if geom.get("normal") is not None:
        attr["extrusion"] = _normal(geom)
    return attr


def _h_line(ctx, space, ent, g, attr):
    return space.add_line(_p3(g.get("start")), _p3(g.get("end")), dxfattribs=attr)


def _h_arc(ctx, space, ent, g, attr):
    return space.add_arc(*_in_plane(g, g.get("center")), _num(g.get("radius"), 1.0),
                         _deg(g.get("start_angle")), _deg(g.get("end_angle")),
                         dxfattribs=attr)


def _h_circle(ctx, space, ent, g, attr):
    return space.add_circle(*_in_plane(g, g.get("center")), _num(g.get("radius"), 1.0),
                            dxfattribs=attr)


def _ellipse_parameter(angle, ratio):
    parameter = math.atan2(math.sin(angle) / ratio, math.cos(angle))
    return angle + math.remainder(parameter - angle, math.tau)


def _h_ellipse(ctx, space, ent, g, attr):
    major = _p3(g.get("major_axis"), (1.0, 0.0, 0.0))
    ratio = min(max(abs(_num(g.get("radius_ratio"), 1.0) or 1.0), 1e-9), 1.0)
    return space.add_ellipse(_p3(g.get("center")), major, ratio,
                             _ellipse_parameter(_num(g.get("start_angle"), 0.0), ratio),
                             _ellipse_parameter(_num(g.get("end_angle"), math.tau), ratio),
                             dxfattribs=attr)


def _h_lwpolyline(ctx, space, ent, g, attr):
    vertices = _plane_vertices(g)
    if not vertices:
        ctx.report.skipped["lwpolyline:no_vertices"] += 1
        return None
    lw = space.add_lwpolyline(vertices, format="vseb", dxfattribs=attr)
    lw.closed = bool(g.get("closed"))
    const_width = _num(g.get("const_width"))
    if const_width:
        lw.dxf.const_width = const_width
    lw.dxf.elevation = _num(g.get("elevation"), vertices[0][0].z)
    return lw


def _h_polyline(ctx, space, ent, g, attr):
    points = _vertex_points(g)
    if not points:
        ctx.report.skipped["polyline:no_vertices"] += 1
        return None
    if ent.get("class") == "AcDb2dPolyline":
        vertices = _plane_vertices(g)
        poly = space.add_polyline2d(vertices, format="vseb", dxfattribs=attr)
        poly.dxf.elevation = (0.0, 0.0, _num(g.get("elevation"), vertices[0][0].z))
    else:
        poly = space.add_polyline3d(points, dxfattribs=attr)
    if g.get("closed"):
        poly.close(True)
    _mark_smoothed(poly, g)
    return poly


_SMOOTHED = {"k2dFitCurvePoly": (2, 0), "k2dQuadSplinePoly": (4, 5), "k2dCubicSplinePoly": (4, 6)}
_ADDED = {"curve_fit": 1, "spline_fit": 8, "spline_control": 16}


def _mark_smoothed(poly, g) -> None:
    added = [v.get("vertex_type") if isinstance(v, dict) else None for v in g["vertices"]]
    if not any(added):
        return
    flag, poly.dxf.smooth_type = _SMOOTHED.get(g.get("legacy_polyline_type"), (0, 0))
    poly.dxf.flags |= flag
    for vertex, kind in zip(poly.vertices, added):
        vertex.dxf.flags |= _ADDED.get(kind, 0)


def _h_point(ctx, space, ent, g, attr):
    return space.add_point(_p3(g.get("position")), dxfattribs=attr)


def _written(text) -> str:
    return str(text or "").replace("^", "^ ")


def _words(ctx, ent, g, attr) -> dict:
    style = ctx.doc.styles.get(_named(ctx.doc.styles, g.get("style"), STANDARD)).dxf
    dxfattribs = dict(attr, style=style.name, width=style.width, oblique=style.oblique)
    dxfattribs["insert"], = _in_plane(g, g.get("position"))
    height = _num(g.get("height"))
    if height:
        dxfattribs["height"] = height
    rotation = _num(g.get("rotation"))
    if rotation:
        dxfattribs["rotation"] = math.degrees(rotation)
    horizontal_mode = _num(g.get("horizontal_mode"))
    vertical_mode = _num(g.get("vertical_mode"))
    state = g.get("is_default_alignment")
    non_default_alignment = (
        state is False
        or (state is None and any(mode is not None and mode != 0.0
                                  for mode in (horizontal_mode, vertical_mode)))
    )
    if non_default_alignment:
        if horizontal_mode is not None:
            dxfattribs["halign"] = int(horizontal_mode)
        if vertical_mode is not None:
            dxfattribs["valign"] = int(vertical_mode)
        align = g.get("alignment_point")
        if align is not None:
            dxfattribs["align_point"], = _in_plane(g, align)
    if horizontal_mode == TextHAlign.MIDDLE and "align_point" not in dxfattribs:
        _keep_middle(ctx, ent, g, dxfattribs)
    return dxfattribs


def _keep_middle(ctx, ent, g, dxfattribs) -> None:
    box = ent.get("bbox") or []
    if len(box) != 6 or box[:3] == box[3:]:
        ctx.report.skipped[f"{g.get('kind')}:middle_point_not_in_ir"] += 1
        return
    middle, = _in_plane(g, tuple(Vec3(box[:3]).lerp(Vec3(box[3:]))))
    slant = dxfattribs["oblique"]
    if slant:
        ctx.report.skipped[f"{g.get('kind')}:middle_point_measured_on_slanted_letters"] += 1
        middle -= Vec3.from_deg_angle(
            dxfattribs.get("rotation", 0.0),
            math.tan(math.radians(slant)) * dxfattribs.get("height", 0.0) / 2)
    dxfattribs.update(halign=int(TextHAlign.MIDDLE), valign=0, align_point=middle)


def _h_text(ctx, space, ent, g, attr):
    return space.add_text(_written(g.get("text")), dxfattribs=_words(ctx, ent, g, attr))


def _h_mtext(ctx, space, ent, g, attr):
    dxfattribs = dict(attr, style=_named(ctx.doc.styles, g.get("style"), STANDARD))
    dxfattribs["insert"] = _p3(g.get("position"))
    height = _num(g.get("height"))
    if height:
        dxfattribs["char_height"] = height
    rotation = _num(g.get("rotation"))
    if rotation:
        dxfattribs["rotation"] = math.degrees(rotation)
    width = _num(g.get("width"))
    if width:
        dxfattribs["width"] = width
    attachment = g.get("attachment_point")
    if isinstance(attachment, (int, float)) and 1 <= int(attachment) <= 9:
        dxfattribs["attachment_point"] = int(attachment)
    return space.add_mtext(_written(g.get("text")), dxfattribs=dxfattribs)


def _h_attribute(ctx, space, ent, g, attr):
    if not hasattr(space, "add_attdef"):
        ctx.report.skipped["attribute:not_in_block_definition"] += 1
        return None
    words = _words(ctx, ent, g, attr)
    attdef = space.add_attdef(str(g.get("tag") or ""), words["insert"],
                              _written(g.get("text")), dxfattribs=words)
    if g.get("prompt"):
        attdef.dxf.prompt = _written(g["prompt"])
    attdef.dxf.flags = sum(bit for field, bit in _ATTDEF_FLAGS.items() if g.get(field))
    if "align_point" in words:
        ctx.report.skipped["attribute:position_is_set_by_autocad"] += 1
    return attdef


_ATTDEF_FLAGS = {"invisible": ATTRIB_INVISIBLE, "constant": ATTRIB_CONST,
                 "verifiable": ATTRIB_VERIFY, "preset": ATTRIB_IS_PRESET}
_NOT_REBUILT = {"DYNAMIC": "dynamic_block_drawn_as_it_looks_now",
                "ANNOTATIVE": "annotative_scales_not_rebuilt",
                "MINSERT": "array_of_one_drawn_as_a_single_block"}


def _instance(ctx, insert, g) -> None:
    semantics = g.get("instance_semantics") or {}
    insert.dxf.update({key: semantics[key] for key in (
        "row_count", "column_count", "row_spacing", "column_spacing") if semantics.get(key)})
    mode = semantics.get("mode")
    if mode in _NOT_REBUILT and insert.mcount == 1:
        ctx.report.skipped["block_reference:" + _NOT_REBUILT[mode]] += 1


def _h_block_reference(ctx, space, ent, g, attr):
    name = str(g.get("block_name") or "")
    if not name:
        ctx.report.skipped["block_reference:no_block_name"] += 1
        return None
    if name not in ctx.doc.blocks:
        try:
            ctx.doc.blocks.new(name=name)
            ctx.report.added["table:block_implicit"] += 1
        except Exception as ex:
            ctx.report.errors[f"block_implicit:{type(ex).__name__}:{str(ex)[:40]}"] += 1
    scale = _p3(g.get("scale"), (1.0, 1.0, 1.0))
    dxfattribs = dict(attr)
    dxfattribs["xscale"], dxfattribs["yscale"], dxfattribs["zscale"] = (
        scale[0] or 1.0, scale[1] or 1.0, scale[2] or 1.0)
    rotation = _num(g.get("rotation"))
    if rotation:
        dxfattribs["rotation"] = math.degrees(rotation)
    insert = space.add_blockref(name, *_in_plane(g, g.get("position")), dxfattribs=dxfattribs)
    for one in g.get("attributes") or []:
        if not isinstance(one, dict):
            continue
        sub = {"extrusion": _normal(g), "rotation": _deg(one.get("rotation"))}
        height = _num(one.get("height"))
        if height:
            sub["height"] = height
        try:
            insert.add_attrib(str(one.get("tag") or ""), _written(one.get("value")),
                              *_in_plane(g, one.get("position")), dxfattribs=sub)
            ctx.report.added["attrib"] += 1
        except Exception as ex:
            ctx.report.errors[f"attrib:{type(ex).__name__}:{str(ex)[:40]}"] += 1
    _instance(ctx, insert, g)
    if ent.get("xclip"):
        clip_dxf.clip(insert, ent["xclip"], ctx.report.skipped)
    return insert


def _h_spline(ctx, space, ent, g, attr):
    degree = int(_num(g.get("degree"), 3) or 3)
    control = [_p3(p) for p in ent.get("spline_control_points") or []]
    fit = [_p3(p) for p in g.get("fit_points") or []]
    if not control and not fit:
        ctx.report.skipped["spline:no_control_or_fit_points"] += 1
        return None
    spline = space.add_spline(dxfattribs=attr)
    spline.dxf.degree = degree
    if control:
        knots = [_num(k, 0.0) for k in ent.get("spline_knots") or []]
        clamped = len(control) + degree + 1
        if len(knots) == clamped:
            spline.control_points = control
            spline.knots = knots
        elif g.get("closed") and len(knots) == len(control) + 1:
            spline.set_closed(control, degree)
            ctx.report.added["spline_periodic"] += 1
        else:
            spline.control_points = control
            spline.knots = open_uniform_knot_vector(len(control), degree + 1)
            ctx.report.added["spline_knots_synthesized"] += 1
    if fit:
        spline.fit_points = fit
    return spline


def _h_solid(ctx, space, ent, g, attr):
    normal, points = _flat_quad(g)
    return space.add_solid(points, dxfattribs=dict(attr, extrusion=normal))


def _h_trace(ctx, space, ent, g, attr):
    normal, points = _flat_quad(g)
    return space.add_trace(points, dxfattribs=dict(attr, extrusion=normal))


def _flat_quad(g):
    corners = _quad_points(g)
    p0, p1, p2, p3 = map(Vec3, corners)
    up = (p3 - p0).cross(p2 - p1)
    normal = _normal({"normal": tuple(-up if up.z < 0 else up)})
    return normal, _in_plane({"normal": normal}, *corners)


def _quad_points(g) -> list:
    return [_p3(g.get(key)) for key in ("p0", "p1", "p2", "p3")]


def _h_wipeout(ctx, space, ent, g, attr):
    boundary = [_p2(p) for p in g.get("clip_boundary") or [] if isinstance(p, (list, tuple))]
    if len(boundary) < 2:
        ctx.report.skipped["wipeout:no_clip_boundary"] += 1
        return None
    wipeout = space.add_wipeout([(0, 0), (1, 1)], dxfattribs=attr)
    wipeout.dxf.update({
        "layer": attr.get("layer", "0"),
        "insert": _p3(g.get("origin")),
        "u_pixel": _p3(g.get("u_vector"), (1.0, 0.0, 0.0)),
        "v_pixel": _p3(g.get("v_vector"), (0.0, 1.0, 0.0)),
        "image_size": _p2(g.get("image_size"), (1.0, 1.0))})
    wipeout.set_boundary_path(boundary)
    return wipeout


def _h_face3d(ctx, space, ent, g, attr):
    face = space.add_3dface(_quad_points(g), dxfattribs=attr)
    for index, visible in enumerate(g.get("edge_visibility") or []):
        if index < 4 and not visible:
            face.set_edge_visibility(index, False)
    return face


_CONTENT_TYPES = {"block": 1, "text": 2}


def _multileader_content(ctx, g, points):
    content = g.get("content") or {"type": "text" if g.get("text") else "none"}
    if content["type"] == "block" and content.get("block_name") not in ctx.doc.blocks:
        ctx.report.skipped["multileader:block_not_defined"] += 1
        content = {"type": "none"}
    return {"position": points[-1], **content}


def _add_multileader(ctx, space, g, points, attr):
    content = _multileader_content(ctx, g, points)
    position, rotation = Vec3(_p3(content["position"])), _num(content.get("rotation"), 0.0)
    if content["type"] == "block":
        builder = space.add_multileader_block(STANDARD, dxfattribs=dict(attr))
        builder.set_content(content["block_name"])
        for value in content.get("attributes") or []:
            builder.set_attribute(value["tag"], _written(value["value"]))
        if len(builder.multileader.block_attribs) < len(content.get("attributes") or []):
            ctx.report.skipped["multileader:attribute_not_in_block_definition"] += 1
    else:
        builder = space.add_multileader_mtext(STANDARD, dxfattribs=dict(attr))
        builder.set_content(_written(g.get("text")), char_height=_num(g.get("height"), 0.0),
                            alignment=TextAlignment((int(content.get("attachment_point") or 1) - 1) % 3 + 1))
    builder.set_connection_properties(landing_gap=0.0, dogleg_length=0.0)
    builder.build(insert=position.vec2, rotation=math.degrees(rotation))
    multileader, context = builder.multileader, builder.context
    if content["type"] == "block":
        context.block.insert, multileader.dxf.block_rotation = position, rotation
        context.block.scale = multileader.dxf.block_scale_vector = Vec3(content.get("scale") or (1, 1, 1))
    else:
        context.mtext.insert, context.mtext.width = position, _num(content.get("width"), 0.0)
        context.text_align_type = context.mtext.alignment - 1
    if content["type"] not in _CONTENT_TYPES:
        ctx.report.added["multileader_without_text"] += 1
        context.mtext = None
    multileader.dxf.content_type = _CONTENT_TYPES.get(content["type"], 0)
    context.base_point = context.base_point.replace(z=position.z)
    numbers = itertools.count()
    context.leaders = [_leader_data(i, leader, numbers)
                       for i, leader in enumerate(g.get("leaders") or [{"lines": [points]}])]
    landing = context.leaders[0].dogleg_length
    multileader.dxf.has_landing = multileader.dxf.has_dogleg = int(landing > 0)
    multileader.dxf.dogleg_length = landing
    return multileader


def _leader_data(index, leader, numbers) -> LeaderData:
    data, landing = LeaderData(), Vec3(_p3(leader.get("landing")))
    data.index, data.dogleg_length = index, landing.magnitude
    if landing:
        data.has_last_leader_line = data.has_dogleg_vector = 1
        data.dogleg_vector = landing.normalize()
    for points in leader["lines"]:
        line = LeaderLine()
        line.index, line.vertices = next(numbers), Vec3.list(_p3(p) for p in points)
        data.last_leader_point = line.vertices.pop() if landing else line.vertices[-1]
        data.lines.append(line)
    return data


def _h_leader(ctx, space, ent, g, attr):
    points = _vertex_points(g)
    if len(points) < 2:
        ctx.report.skipped["leader:too_few_vertices"] += 1
        return None
    if ent.get("dxf_name") == "MULTILEADER":
        try:
            return _add_multileader(ctx, space, g, points, attr)
        except Exception as ex:
            ctx.report.errors[f"multileader:{type(ex).__name__}:{str(ex)[:40]}"] += 1
            ctx.report.skipped["leader:multileader_build_failed"] += 1
    try:
        leader = space.add_leader(points, dimstyle=ctx.dim_style_ref,
                                 dxfattribs=dict(attr))
    except Exception as ex:
        ctx.report.errors[f"leader:{type(ex).__name__}:{str(ex)[:40]}"] += 1
        ctx.report.added["leader_polyline_fallback"] += 1
        return space.add_polyline3d(points, dxfattribs=attr)
    if isinstance(g.get("has_arrow_head"), bool):
        leader.dxf.has_arrowhead = 1 if g["has_arrow_head"] else 0
    leader.dxf.path_type = 1 if g.get("splined") else 0
    return leader


def _h_ray(ctx, space, ent, g, attr):
    base_point = _explicit_p3(g.get("base_point"))
    unit_dir = _explicit_p3(g.get("unit_dir"))
    if base_point is None or unit_dir is None or not any(unit_dir):
        ctx.report.skipped["ray:no_geom"] += 1
        return None
    return space.add_ray(base_point, unit_dir, dxfattribs=attr)


def _h_xline(ctx, space, ent, g, attr):
    base_point = _explicit_p3(g.get("base_point"))
    unit_dir = _explicit_p3(g.get("unit_dir"))
    if base_point is None or unit_dir is None or not any(unit_dir):
        ctx.report.skipped["xline:no_geom"] += 1
        return None
    return space.add_xline(base_point, unit_dir, dxfattribs=attr)


_LINEAR_POINTS = {"defpoint": "dim_line_point", "defpoint2": "xline1_point",
                  "defpoint3": "xline2_point"}
_ARC_POINTS = {"defpoint": "arc_point", "defpoint2": "xline1_point",
               "defpoint3": "xline2_point", "defpoint4": "center"}

_DIMENSIONS = {
    "AcDbRotatedDimension": ("DIMENSION", 0, _LINEAR_POINTS),
    "AcDbAlignedDimension": ("DIMENSION", 1, _LINEAR_POINTS),
    "AcDb2LineAngularDimension": ("DIMENSION", 2, {
        "defpoint": "xline2_end", "defpoint2": "xline1_start", "defpoint3": "xline1_end",
        "defpoint4": "xline2_start", "defpoint5": "arc_point"}),
    "AcDbDiametricDimension": ("DIMENSION", 3, {
        "defpoint": "far_chord_point", "defpoint4": "chord_point"}),
    "AcDbRadialDimension": ("DIMENSION", 4, {
        "defpoint": "center", "defpoint4": "chord_point"}),
    "AcDb3PointAngularDimension": ("DIMENSION", 5, _ARC_POINTS),
    "AcDbArcDimension": ("ARC_DIMENSION", 5, _ARC_POINTS),
    "AcDbOrdinateDimension": ("DIMENSION", 6, {
        "defpoint": "origin", "defpoint2": "defining_point", "defpoint3": "leader_end_point"}),
}


def _h_mline(ctx, space, ent, g, attr):
    args = mlines.line_args(g)
    if args is None or not mline_dxf.has_style(ctx.doc, args["style"]):
        ctx.report.skipped[f"mline:{mlines.reason(g)}"] += 1
        return None
    return mline_dxf.add_line(space, args, attr)


def _h_dimension(ctx, space, ent, g, attr):
    block_name = str(ent.get("dim_block_name") or "")
    if ctx.inline_block_dims and block_name in ctx.block_defs:
        count = 0
        for sub in ctx.block_defs[block_name].get("def_entities") or []:
            if _add_entity(ctx, space, sub) is not None:
                count += 1
        ctx.report.added["dim_inlined"] += 1
        if not count:
            ctx.report.skipped["dimension:inlined_empty_block"] += 1
        return None
    dxftype, dimtype, anchors = _DIMENSIONS.get(ent.get("class"),
                                                _DIMENSIONS["AcDbRotatedDimension"])
    points = {key: g.get(name, ent.get(name)) for key, name in anchors.items()}
    if None in points.values():
        ctx.report.skipped["dimension:variant_not_rebuildable"] += 1
        return None
    ordinate_type = DIM_ORDINATE_TYPE if g.get("use_x_axis") else 0
    dim = space.new_entity(dxftype, dxfattribs={
        **attr, **{key: _p3(point) for key, point in points.items()},
        "dimtype": dimtype | DIM_BLOCK_EXCLUSIVE | ordinate_type,
        "dimstyle": _named(ctx.doc.dimstyles, g.get("style"), ctx.dim_style_ref),
        "text": _written(g.get("text"))})
    if g.get("position") is not None:
        dim.dxf.text_midpoint = _p3(g["position"])
    if g.get("rotation") is not None:
        dim.dxf.angle = _deg(g["rotation"])
    if ent.get("leader_length") is not None:
        dim.dxf.leader_length = _num(ent["leader_length"], 0.0)
    if block_name:
        dim.dxf.geometry = block_name
    measurement = _num(g.get("measurement"))
    if measurement is not None:
        dim.dxf.actual_measurement = measurement
    return dim


def _edge_ccw(edge: dict) -> bool:
    for key in ("counterclockwise", "ccw"):
        if isinstance(edge.get(key), bool):
            return edge[key]
    return True


def _edge_sweep(edge: dict, ratio: float = 1.0) -> tuple:
    start, end = (math.degrees(_ellipse_parameter(_num(edge.get(key), 0.0), 1.0 / ratio))
                  for key in ("start_angle", "end_angle"))
    ccw = _edge_ccw(edge)
    return (start, end, ccw) if ccw else (360.0 - end, 360.0 - start, ccw)


def _edge_ellipse(ctx, path, edge) -> bool:
    center = _p2(edge.get("center"))
    full_major = edge.get("major")
    if full_major is not None:
        vector = _p2(full_major, (1.0, 0.0))
        major_radius = math.hypot(vector[0], vector[1])
    else:
        unit = _p2(edge.get("major_axis"), (1.0, 0.0))
        major_radius = abs(_num(edge.get("major_radius"), 1.0) or 1.0)
        vector = (unit[0] * major_radius, unit[1] * major_radius)
    if major_radius <= 0.0:
        ctx.report.skipped["hatch_edge:ellipse_zero_major_radius"] += 1
        return False
    ratio = _num(edge.get("ratio"))
    if ratio is None:
        ratio = _num(edge.get("radius_ratio"))
    if ratio is None:
        minor_radius = abs(_num(edge.get("minor_radius"), major_radius) or major_radius)
        ratio = minor_radius / major_radius
    ratio = min(max(abs(ratio), 1e-9), 1.0)
    path.add_ellipse(center, vector, ratio, *_edge_sweep(edge, ratio))
    return True


def _apply_edge_path(ctx, hatch, loop) -> int:
    path = hatch.paths.add_edge_path(int(_num(loop.get("loop_type"), 1)))
    added = 0
    for edge in loop.get("edges") or []:
        if not isinstance(edge, dict):
            continue
        kind = str(edge.get("type") or "")
        if kind == "line":
            path.add_line(_p2(edge.get("start")), _p2(edge.get("end")))
            added += 1
        elif kind in ("circ_arc", "arc"):
            path.add_arc(_p2(edge.get("center")), _num(edge.get("radius"), 1.0),
                         *_edge_sweep(edge))
            added += 1
        elif kind in ("ellipse_arc", "ell_arc", "ellipse"):
            if _edge_ellipse(ctx, path, edge):
                added += 1
        elif kind == "spline":
            control = [_p2(p) for p in edge.get("control") or []]
            if control:
                path.add_spline(
                    control_points=control,
                    knot_values=[_num(k, 0.0) for k in edge.get("knots") or []] or None,
                    weights=[_num(w, 1.0) for w in edge.get("weights") or []] or None,
                    degree=int(_num(edge.get("degree"), 3) or 3),
                    periodic=1 if edge.get("periodic") else 0)
                added += 1
            else:
                ctx.report.skipped["hatch_edge:spline_without_control_points"] += 1
        else:
            ctx.report.skipped[f"hatch_edge:{kind or 'unnamed'}"] += 1
    return added


def _apply_boundaries(ctx, hatch, g) -> int:
    loops = 0
    for loop in g.get("loops") or []:
        if not isinstance(loop, dict):
            continue
        vertices = loop.get("vertices")
        if isinstance(vertices, list) and vertices:
            points = []
            for v in vertices:
                pt = _p3(v) if not isinstance(v, dict) else _p3(v.get("point"))
                bulge = _num(v.get("bulge"), 0.0) if isinstance(v, dict) else 0.0
                points.append((pt[0], pt[1], bulge))
            hatch.paths.add_polyline_path(
                points, is_closed=bool(loop.get("closed", hatch.dxftype() == "HATCH")),
                flags=int(_num(loop.get("loop_type"), 1)))
            loops += 1
            continue
        if _apply_edge_path(ctx, hatch, loop) > 0:
            loops += 1
        else:
            hatch.paths.paths.pop()
    return loops


_DERIVED = 4


def _h_hatch(ctx, space, ent, g, attr):
    hatch = space.add_hatch(attr.get("color", ezdxf.const.BYLAYER), dxfattribs=dict(
        attr, elevation=(0, 0, _num(g.get("elevation"), 0.0))))
    hatch_dxf.fill(hatch, g, ctx.report.skipped)
    if _apply_boundaries(ctx, hatch, g) == 0:
        space.delete_entity(hatch)
        ctx.report.skipped["hatch:hatch_no_boundary"] += 1
        return None
    if any(path.path_type_flags & _DERIVED for path in hatch.paths):
        hatch.dxf.pixel_size = 1.0
    if g.get("is_associative"):
        hatch.dxf.associative = 1
        if g.get("assoc_source_handles"):
            ctx.ties.append((hatch, g["assoc_source_handles"]))
    return hatch


def _h_mpolygon(ctx, space, ent, g, attr):
    mpolygon = space.add_mpolygon(attr.get("color", ezdxf.const.BYLAYER), dxfattribs=dict(
        attr, elevation=(0, 0, _num(g.get("elevation"), 0.0))))
    if _apply_boundaries(ctx, mpolygon, g) == 0:
        space.delete_entity(mpolygon)
        ctx.report.skipped["mpolygon:no_boundary"] += 1
        return None
    if g.get("pattern_name", "SOLID") != "SOLID":
        ctx.report.skipped["mpolygon:pattern_lines_not_in_ir"] += 1
    return mpolygon


_HANDLERS = {
    "line": _h_line,
    "arc": _h_arc,
    "circle": _h_circle,
    "ellipse": _h_ellipse,
    "lwpolyline": _h_lwpolyline,
    "polyline": _h_polyline,
    "point": _h_point,
    "text": _h_text,
    "mtext": _h_mtext,
    "attribute": _h_attribute,
    "block_reference": _h_block_reference,
    "spline": _h_spline,
    "hatch": _h_hatch,
    "mpolygon": _h_mpolygon,
    "solid": _h_solid,
    "trace": _h_trace,
    "face3d": _h_face3d,
    "wipeout": _h_wipeout,
    "leader": _h_leader,
    "ray": _h_ray,
    "xline": _h_xline,
    "dimension": _h_dimension,
    "mline": _h_mline,
}

SUPPORTED_KINDS = frozenset(_HANDLERS)


def _add_entity(ctx: _Ctx, space, ent: dict):
    geom = ent.get("geometry") or {}
    kind = str(geom.get("kind") or "unsupported")
    reason = _UNREBUILDABLE.get(kind)
    if reason is not None:
        ctx.report.skipped[f"{kind}:{reason}"] += 1
        return None
    handler = _HANDLERS.get(kind)
    if handler is None:
        ctx.report.skipped[f"{kind}:unrecognized_kind"] += 1
        return None
    try:
        created = handler(ctx, space, ent, geom, _entity_attribs(ctx, ent))
    except Exception as ex:
        ctx.report.errors[f"{kind}:{type(ex).__name__}:{str(ex)[:40]}"] += 1
        return None
    if created is not None:
        ctx.report.added[kind] += 1
        ctx.drawn[ent.get("handle")] = created
    return created


def _target_space(ctx: _Ctx, ent: dict):
    space = str(ent.get("space") or "model")
    if space == "paper":
        return ctx.papers.get(ent.get("owner_handle"), ctx.doc.paperspace())
    return ctx.doc.modelspace()


def _build_layouts(doc, ir: dict, report: BuildReport) -> dict:
    papers, active = {}, paper_owners(ir)
    records = [r for r in ir.get("layouts") or [] if isinstance(r, dict) and r.get("tab_order")]
    for record in sorted(records, key=lambda r: r.get("block_table_record_handle") not in active):
        owner, name = record.get("block_table_record_handle"), str(record.get("name"))
        try:
            if owner in active and name != doc.paperspace().name:
                doc.layouts.rename(doc.paperspace().name, name)
            papers[owner] = doc.paperspace(name) if name in doc.layouts else doc.layouts.new(name)
        except Exception as ex:
            report.errors[f"layout:{type(ex).__name__}:{str(ex)[:40]}"] += 1
    return papers


_LAYOUT_BLOCKS = ("*MODEL_SPACE", "*PAPER_SPACE")


def _every_entity(ir: dict) -> list:
    entities = list(ir.get("entities") or [])
    for block in ir.get("block_definitions") or []:
        entities += (block or {}).get("def_entities") or []
    return [ent for ent in entities if isinstance(ent, dict)]


def _set_wipeout_frame(doc: Drawing, ir: dict) -> None:
    framed = {bool(ent["geometry"].get("frame_on")) for ent in _every_entity(ir)
              if (ent.get("geometry") or {}).get("kind") == "wipeout"}
    if framed:
        variables = (ir.get("database") or {}).get("header_vars") or {}
        frame = (variables.get("WIPEOUTFRAME") or 1) if True in framed else 0
        doc.set_wipeout_variables(int(frame > 0))
        doc.rootdict["AcDbVariableDictionary"].set_or_add_dict_var("WIPEOUTFRAME", str(frame))


def _drawn_blocks(ir: dict) -> set:
    return {name for ent in _every_entity(ir)
            for name in (ent.get("dim_block_name"), (ent.get("geometry") or {}).get("block_name"))}


def _build_block_definitions(ctx: _Ctx, ir: dict) -> None:
    drawn, empty = _drawn_blocks(ir), []
    for block in ir.get("block_definitions") or []:
        if not isinstance(block, dict):
            continue
        name = str(block.get("name") or "").strip()
        upper = name.upper()
        if not name or any(upper.startswith(p) for p in _LAYOUT_BLOCKS):
            continue
        if name in ctx.doc.blocks:
            ctx.report.skipped[f"block:{name[:24]}:already_defined"] += 1
            continue
        anonymous = bool(block.get("anonymous"))
        if anonymous and name.upper().startswith("*D") and name not in drawn:
            ctx.report.skipped["block:dimension_picture_not_drawn"] += 1
            continue
        try:
            layout = ctx.doc.blocks.new(name=name, base_point=_p3(block.get("origin")),
                                        dxfattribs={"flags": int(anonymous)})
        except Exception as ex:
            ctx.report.errors[f"block:{type(ex).__name__}:{str(ex)[:40]}"] += 1
            continue
        ctx.report.added["table:block_definition"] += 1
        empty.append((layout, block.get("def_entities") or []))
    for layout, members in empty:
        for sub in members:
            if isinstance(sub, dict):
                _add_entity(ctx, layout, sub)


def build_dxf_from_ir(ir: dict, out_path=None, *, inline_block_dims: bool = False,
                      dxfversion: str = DEFAULT_DXFVERSION):
    if not isinstance(ir, dict):
        raise TypeError("ir must be a dwg_graph_ir.v1 dict")
    report = BuildReport()
    ir = _of_this_drawing(ir, report)
    doc = ezdxf.new(dxfversion)
    _build_linetypes(doc, ir, report)
    _build_layers(doc, ir, report)
    _build_text_styles(doc, ir, report)
    _build_app_ids(doc, ir, report)
    _build_mline_styles(doc, ir, report)
    dim_style_ref = _build_dim_styles(doc, ir, report)
    ctx = _Ctx(doc=doc, report=report, dim_style_ref=dim_style_ref,
               inline_block_dims=inline_block_dims,
               block_defs={str(b.get("name") or ""): b
                           for b in ir.get("block_definitions") or []
                           if isinstance(b, dict)},
               papers=_build_layouts(doc, ir, report))
    _build_xrefs(doc, ir, report)
    _set_wipeout_frame(doc, ir)
    _build_block_definitions(ctx, ir)
    _point_at_own_arrows(doc)
    for ent in ir.get("entities") or []:
        if not isinstance(ent, dict):
            continue
        if str(ent.get("space") or "model") == "block":
            report.skipped["entity:block_space_duplicate"] += 1
            continue
        _add_entity(ctx, _target_space(ctx, ent), ent)
    for hatch, sources in ctx.ties:
        hatch_dxf.tie(hatch, sources, ctx.drawn, report.skipped)
    if out_path is not None:
        path = Path(out_path)
        path.parent.mkdir(parents=True, exist_ok=True)
        doc.saveas(str(path))
    return doc, report


def main(argv=None) -> int:
    parser = argparse.ArgumentParser(description="Rebuild a DXF from a dwg_graph_ir.v1 IR")
    parser.add_argument("ir_path", help="IR JSON path")
    parser.add_argument("out_path", help="DXF path to write")
    parser.add_argument("--inline-block-dims", action="store_true",
                        help="expand block-internal dimensions (#51 rc53 fallback)")
    parser.add_argument("--dxfversion", default=DEFAULT_DXFVERSION)
    args = parser.parse_args(argv)
    ir = json.loads(Path(args.ir_path).read_text(encoding="utf-8-sig"))
    _, report = build_dxf_from_ir(ir, args.out_path,
                                  inline_block_dims=args.inline_block_dims,
                                  dxfversion=args.dxfversion)
    print(json.dumps(report.to_dict(), ensure_ascii=False, indent=2))
    return 0


if __name__ == "__main__":
    sys.exit(main())
