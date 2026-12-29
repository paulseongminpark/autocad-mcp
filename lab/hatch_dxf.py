from __future__ import annotations

import math

from ezdxf import colors
from ezdxf.entities.pattern import Pattern, PatternLine
from ezdxf.lldxf.const import GRADIENT_TYPES


def fill(hatch, geometry: dict, skipped) -> None:
    solid = bool(geometry.get("is_solid_fill"))
    name = str(geometry.get("pattern_name") or "SOLID")
    hatch.dxf.update({
        "solid_fill": int(solid),
        "pattern_name": name,
        "pattern_type": int(geometry.get("pattern_type", 1)),
        "pattern_angle": math.degrees(geometry.get("pattern_angle") or 0.0),
        "pattern_scale": geometry.get("pattern_scale") or 1.0,
        "pattern_double": int(bool(geometry.get("pattern_double"))),
        "hatch_style": int(geometry.get("hatch_style", 0))})
    origin = geometry.get("pattern_origin") or (0.0, 0.0)
    if any(origin):
        hatch.set_xdata("ACAD", [(1010, (*origin[:2], 0.0))])
    if geometry.get("is_gradient"):
        _gradient(hatch, geometry, skipped)
    elif not solid:
        _pattern(hatch, geometry.get("pattern_definitions"), skipped)


def _pattern(hatch, lines, skipped) -> None:
    if lines:
        hatch.pattern = Pattern([
            PatternLine(math.degrees(line["angle"]), line["base"], line["offset"],
                        line.get("dashes") or []) for line in lines])
        return
    skipped["hatch_pattern:lines_not_in_ir"] += 1
    dxf = hatch.dxf
    hatch.set_pattern_fill(dxf.pattern_name, dxf.color, dxf.pattern_angle, dxf.pattern_scale,
                           dxf.pattern_double, dxf.hatch_style, dxf.pattern_type)


def _gradient(hatch, geometry, skipped) -> None:
    name = str(geometry.get("gradient_name") or "LINEAR").upper()
    if name not in GRADIENT_TYPES:
        skipped["hatch_gradient:shape_not_in_dxf"] += 1
        return
    color = _shown_color(hatch)
    hatch.set_gradient(color, color, math.degrees(geometry.get("gradient_angle") or 0.0), name=name)
    skipped["hatch_gradient:colors_not_in_ir"] += 1


def _shown_color(hatch):
    layers, index = hatch.doc.layers, hatch.dxf.color
    if hatch.rgb is not None:
        return colors.RGB(*hatch.rgb)
    if index == colors.BYLAYER and hatch.dxf.layer in layers:
        layer = layers.get(hatch.dxf.layer)
        if layer.rgb is not None:
            return colors.RGB(*layer.rgb)
        index = layer.color
    return colors.aci2rgb(index if 0 < index < 256 else 7)


def tie(hatch, sources, drawn: dict, skipped) -> None:
    objects = [[drawn.get(handle) for handle in loop] for loop in sources]
    if len(objects) != len(hatch.paths) or not all(
            one is not None and one.dxf.owner == hatch.dxf.owner
            for loop in objects for one in loop):
        hatch.dxf.associative = 0
        skipped["hatch:boundary_object_not_drawn"] += 1
        return
    for path, loop in zip(hatch.paths, objects):
        hatch.associate(path, loop)
    hatch.dxf.associative = 1
