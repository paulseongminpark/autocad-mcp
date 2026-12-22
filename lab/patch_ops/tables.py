#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""patch_ops.tables -- symbol-table write ops (CAD OS Layer, Lane E family
split).

Symbol-table ops (layer/linetype/dimstyle/textstyle). create_layer (->
write.layer.create), create_dimstyle (-> write.dimstyle.create),
create_linetype (-> write.linetype.create), and create_textstyle (->
write.textstyle.create) all have live native handlers here today -- every
D-class TABLES-tier symbol table now has a record-level write path.

CADOS F8 / H-5: set_layer used to live in this module, also mapped to
write.layer.create. That was an active fake-success -- write.layer.create
only ENSURES a layer exists, it ignores 'handle' and never reassigns an
existing entity's layer, so a set_layer op "succeeded" without mutating
anything. set_layer now lives in patch_ops.entities, mapped to the real
relayer modify.entity.common (which takes 'handle' + 'set_layer' and calls
AcDbEntity::setLayer on the resolved entity -- see
src/Ariadne.AcadNative/families/m08g_handlers.inc and the live Lane-A probe
lab/probe_modify.py::run_probe_common).

w3-tables (D-class TABLES tier): write.layer.create is now an upsert -- an
existing layer's properties are updated (never just a has()-check no-op), so
color_index/linetype/lineweight/plottable/frozen/off/locked all round-trip
through re-extraction (symbol_tables.layers[], see AriadneNativeJob.cpp's
upsertLayerRecord). Only fields present in ``args`` are forwarded; an absent
field is left untouched on the native side, never defaulted/injected here.

w3-dimstyle + p1-dimvars (D-class TABLES tier): write.dimstyle.create is the
SAME upsert shape for the DIMSTYLE table -- AcDbDimStyleTableRecord exposes
~78 dimension variables (dbdimvar.h). p1-dimvars extended the native side
(AriadneNativeJob.cpp's DimStylePropertyArgs) from the original
representative 10-field subset to the full honestly-settable surface, and
the passthrough allow-lists below now cover every wired field -- any DIMVAR
NOT in one of these tuples is a measured, documented exclusion (see
D:/dev/.build/cados_plan/runs/waveP/dimvars/build_log.md), not a silent gap.

w3-ltts (D-class TABLES tier): write.linetype.create is the SAME upsert
shape for the LINETYPE table -- name + description (comments) + a simple
dash pattern (``dash_lengths``, a plain list of numbers: positive=dash,
negative=gap, 0=dot, per DXF/AutoCAD LINETYPE semantics). Complex-linetype
shape/text embedding is out of scope (see AriadneNativeJob.cpp's
linetypesRichJson docstring) -- an honest gap, not a fake write. Supplying
``dash_lengths`` always replaces the whole pattern; there is no partial
per-index update (AutoCAD's own setNumDashes/setDashLengthAt pair has no
concept of one). Live-verified quirk (see AriadneNativeJob.cpp's
applyLinetypeProperties): AutoCAD's core LTYPE persistence ties the comments
field to the dash-pattern recompute trigger, so a description-only update on
an EXISTING linetype silently reverted until the native handler was made to
re-apply the record's own current dash pattern alongside it -- this is
handled natively; callers do not need to work around it themselves.

w3-ltts (TEXTSTYLE): write.textstyle.create is the same upsert shape for the
TEXTSTYLE table -- font/bigfont file references (``font_file``/
``big_font_file``, plain strings AutoCAD stores verbatim, unlike a LAYER's
linetype which must resolve to an in-database object), ``height``/
``width_factor``/``oblique_angle`` (textSize/xScale/obliquingAngle -- field
names match schemas/dwg_graph_ir.v1.schema.json's pre-existing
text_style_record $def, not the raw ObjectARX method names), and the two
named boolean state flags AutoCAD exposes for a style (``is_shape_file``/
``is_vertical``). setFont()'s Windows-typeface path and priorSize() are out
of scope -- an honest gap, not a fake write.

p9-tables2 (D-class TABLES tier, wave-P2): write.ucs.create is the SAME
upsert shape for the UCS table -- AcDbUCSTableRecord (dbsymtb.h) is a small,
COMPLETE class, so origin/x_axis/y_axis is its entire settable surface (not
a partial subset like DIMSTYLE). These are this module's first point/vector-
valued fields: each travels as a nested {"x","y","z"} object (see
AriadneNativeJob.cpp's jsonFindPoint3/UcsPropertyArgs), passed through
verbatim -- no bool->int coercion needed since none of the 3 fields are
flag-shaped.

p9-tables2 (VIEW): write.view.create is the SAME upsert shape for the VIEW
table -- a REPRESENTATIVE subset of AcDbAbstractViewTableRecord's "camera"
properties (center/height/width/target/view_direction/twist/lens_length/
perspective_enabled/front_clip_distance/front_clip_enabled/
back_clip_distance/back_clip_enabled -- see AriadneNativeJob.cpp's
ViewPropertyArgs). center is a nested {"x","y"} 2D point; target/
view_direction are {"x","y","z"}. perspective_enabled/front_clip_enabled/
back_clip_enabled are flag-shaped (bool->int coercion, same as LAYER's
plottable/frozen/off/locked). Excluded (honest gap): isPaperspaceView,
category_name/layer_state (strings), layout/camera/sun/visual_style/
background (object-id refs), thumbnail/preview image, annotation scale,
UCS-per-view association.

p9-tables2 (VPORT): write.vport.create is the SAME upsert shape for the
VPORT table -- the viewport-specific subset VportPropertyArgs
(AriadneNativeJob.cpp) writes: the paperspace/screen rectangle
(lower_left/upper_right) plus the SAME shared AcDbAbstractViewTableRecord
center/height/width/target/view_direction/twist VIEW already certifies,
plus viewport-only interactive-editing toggles (ucs_follow_mode/
circle_sides/grid_enabled/snap_enabled/snap_angle/ucs_per_viewport).
lower_left/upper_right/center are nested {"x","y"} 2D points; target/
view_direction are {"x","y","z"}. ucs_follow_mode/grid_enabled/
snap_enabled/ucs_per_viewport are flag-shaped (bool->int coercion);
circle_sides is a plain int passthrough. Excluded (honest gap): lens_
length/perspective/clip-plane fields (already proven on this shared base
class via VIEW, not re-certified here); number() (read-only); the vestigial
fastZoomsEnabled; icon/gridIncrements/snapBase/snapIncrements/snapPair/
isometricSnapEnabled/GridDisplay sub-group (narrowed to one representative
field per concern); background/visualStyle/sunId/lighting (object-id or
complex nested refs); the richer UCS query/set API. NOTE: AutoCAD may
legitimately store multiple VPORT records named "*Active" (one per active
tiled viewport pane) -- callers of this op must never pass name="*Active".
"""
from __future__ import annotations

from typing import Any, Dict, Optional

# patch op id -> native ObjectARX write op (operations.json, status
# "implemented"). Only these have a live native handler today.
WRITE_OP_MAP: Dict[str, str] = {
    "create_layer": "write.layer.create",
    "create_dimstyle": "write.dimstyle.create",
    "create_linetype": "write.linetype.create",
    "create_textstyle": "write.textstyle.create",
    "create_ucs": "write.ucs.create",
    "create_view": "write.view.create",
    "create_vport": "write.vport.create",
}


def ir_op_for(ent: Dict[str, Any]) -> Optional[Dict[str, Any]]:
    """No IR entity kind regenerates a symbol-table op yet; always None."""
    return None
