from __future__ import annotations

import math

from ezdxf.entities import MLine, MLineStyle

_STYLE_FLAGS = {
    "filled": MLineStyle.FILL,
    "show_miters": MLineStyle.MITER,
    "start_square_cap": MLineStyle.START_SQUARE,
    "start_inner_arcs": MLineStyle.START_INNER_ARC,
    "start_round_cap": MLineStyle.START_ROUND,
    "end_square_cap": MLineStyle.END_SQUARE,
    "end_inner_arcs": MLineStyle.END_INNER_ARC,
    "end_round_cap": MLineStyle.END_ROUND,
}


def add_style(doc, record: dict) -> None:
    name = record["name"]
    if name in doc.mline_styles:
        style = doc.mline_styles.get(name)
        style.elements.elements.clear()
    else:
        style = doc.mline_styles.new(name)
    style.dxf.description = record.get("description") or ""
    style.dxf.fill_color = record.get("fill_color_index", 256)
    style.dxf.start_angle = math.degrees(record.get("start_angle", math.pi / 2))
    style.dxf.end_angle = math.degrees(record.get("end_angle", math.pi / 2))
    style.dxf.flags = sum(bit for field, bit in _STYLE_FLAGS.items() if record.get(field))
    for element in record.get("elements") or []:
        linetype = element.get("linetype") or "ByLayer"
        style.elements.append(element["offset"], element.get("color_index", 256),
                              linetype if linetype in doc.linetypes else "ByLayer")


def add_line(space, args: dict, attribs: dict):
    flags = ((0 if args["start_caps"] else MLine.SUPPRESS_START_CAPS)
             | (0 if args["end_caps"] else MLine.SUPPRESS_END_CAPS))
    return space.add_mline(
        args["points"], close=args["closed"],
        dxfattribs={**attribs, "style_name": args["style"], "scale_factor": args["scale"],
                    "justification": args["justification"], "extrusion": args["normal"],
                    "flags": flags})


def has_style(doc, name: str) -> bool:
    return name in doc.mline_styles and len(doc.mline_styles.get(name).elements) > 0
