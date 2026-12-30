# The drawing as JSON (`dwg_graph_ir.json`)

`dwg_graph_ir.json` is one drawing written out as one JSON file: every entity, layer, block, layout and dictionary, joined by handle. A handle is the hexadecimal number AutoCAD gives each object and keeps for its whole life in that file. `query`, `get-entity`, `validate`, `diff` and `visual` read this file, so AutoCAD is needed once, to write it.

```
autocad-mcp inspect --dwg a.dwg --out D:\work\a
autocad-mcp query --ir D:\work\a\dwg_graph_ir.json --sql "SELECT layer, dxf_name, count(*) AS n FROM entities WHERE space='model' GROUP BY layer, dxf_name ORDER BY n DESC"
```

The second command answers with `columns` and `rows`, for example `["0", "DIMENSION", 9]`.

The names and types of all fields are in `schemas/dwg_graph_ir.v1.schema.json`; files written by `inspect` pass it. That schema also names optional fields which `inspect` does not write, such as `codepage`, `classes`, `custom_objects`, `reactors` and `spatial_index`. This page says what the names do not tell.

## Sections

| Section | Holds |
|---|---|
| `source` | the drawing's path, size and SHA-256, and the time it was read |
| `database` | units, `INSBASE`, header variables and the extents |
| `symbol_tables` | layers, linetypes, text and dimension styles, UCS, views, viewports, application names, block table records; `mline_styles` only when the drawing holds a multiline or a multiline style of its own |
| `entities` | everything drawn in model space and in the paper layouts |
| `block_definitions` | each block, with its own entities in `def_entities` |
| `block_references` | one line per INSERT, from `entities` and from inside blocks |
| `xrefs` | attached drawings and whether they were found |
| `dictionaries` | the drawing's named object dictionary, by key and handle |
| `layouts`, `extension_dictionaries`, `xrecords` | as in the drawing |
| `diagnostics` | counts, and what was not read |

- `database.extents` is the box around everything model space shows, measured while reading: hidden entities, frozen layers and what a clip cuts away do not count. In an empty drawing the smallest value is 1e20 and the largest -1e20, as in AutoCAD. `extents_stored` are `EXTMIN` and `EXTMAX` as somebody last saved them; AutoCAD does not always keep them up to date.
- `modelspace_realized_extent_receipt` always says `BLOCKED`: the program does not compute the exact extent of all entities.
- Linetypes, text styles and blocks of a loaded xref are listed under their `xref|name`. What an xref draws in its own model space is not in the file; run `inspect` on that drawing.
- An xref to a file with the same name as the drawing itself is read like any other. An open drawing in AutoCAD leaves it out.
- `sortents` on a block table record is the draw order, as pairs of entity handle and sort handle. It is there only when somebody changed the order.

## An entity

```json
{
  "handle": "27E", "class": "AcDbLine", "dxf_name": "LINE", "owner_handle": "1F",
  "space": "model", "layout": "Model", "layer": "KINDS",
  "geometry": { "kind": "line", "start": [1.0, 2.0, 0.0], "end": [11.0, 12.0, 3.0] },
  "stable_id": "sha256:...", "stable_id_ordinal": 0
}
```

- **Angles** are radians. Hatch edges also carry `start_angle_wcs_deg` and `end_angle_wcs_deg`, in degrees.
- **`bbox`** is `[minX, minY, minZ, maxX, maxY, maxZ]`, in drawing coordinates. In `def_entities` it is in the coordinates of the block. For an INSERT it covers all the block holds, also what is hidden or clipped. It is `[]` for a RAY, an XLINE and an entity that has no extent. A wall, door, stair or other architectural object has the x and y of its plan and the z of its model.
- **`color_index`** is 0 for ByBlock and 256 for ByLayer; `true_color` is there only for an RGB colour. `lineweight` is in 1/100 mm, with -1 for ByLayer, -2 for ByBlock and -3 for the default.
- **`redrawable`** is there only as `false`, for a multiline that its other fields do not draw again as it is, because somebody cut a gap into it.
- **`visible`** is there only as `false`, for an entity that somebody hid. Whether its layer is off or frozen is in `symbol_tables.layers`.
- **`xdata`** is a list of `{app, items}`; each item is `{code, value}`.
- **`xclip`** is there when the INSERT is clipped. `boundary_wcs` is the clip outline in world coordinates.
- **Annotative objects**, which have one size for each annotation scale, have the size that the Model tab shows, also when the drawing was saved in a layout.
- **`source.decoded: false`** with `geometry.kind: "unsupported"` means the entity exists and its shape is not read, for example a table, a tolerance, a light or an object of a program that is not installed. Such entities count in `diagnostics.coverage.proxy_or_undecoded_count`.

**Blocks.** `definition_to_owner_transform` is the 4×4 matrix AutoCAD itself uses, row by row: multiply it by a point of the block and you get the point in the drawing that holds the INSERT. Use it instead of `position`, `scale` and `rotation`. For an array of inserts it is the first cell, and `instance_semantics` has the rows, columns and spacing. `effective_name` is the name of the dynamic block when `block_name` is an anonymous one such as `*U12`.

**Multileaders** have the kind `leader` and the `dxf_name` `MULTILEADER`. `content` says what one shows, a text, a block with its attribute values, or nothing, and where. `leaders` has the vertices of each line and the `landing`, the short straight piece between the lines and the content. `vertices` has the same points in one list.

**Dimensions.** `dim_block_name` names the block that holds the drawn picture of the dimension. There can be more `*D` blocks than dimensions: an annotative dimension has one for each of its annotation scales, a deleted dimension can leave its block behind, and a loaded xref brings its own as `*D|REF…` while its dimensions stay in the xref's file. A `*D` block that no `dim_block_name` names is not drawn by this file.

**Arcs, circles and 2D polylines** also have `plane_basis_owner`: the origin and axes of the plane in which their angles and bulges are measured. An arc with the normal `(0, 0, -1)` runs clockwise when seen from above, and the basis says so.

**Smoothed 2D polylines**, made with PEDIT, have vertices that nobody drew. `vertex_type` marks them: `spline_control` is a corner of the frame, which is not on the drawn line, and `spline_fit` and `curve_fit` are points that AutoCAD added on it. To get the line that AutoCAD shows, leave out the `spline_control` vertices.

## `stable_id`

A handle says that it is the same object. `stable_id` says that it is the same content: a SHA-256 over the kind, layer, space and geometry, with numbers rounded to 0.000001. Handles, colour, linetype, xdata and `bbox` do not take part. Two identical lines have the same `stable_id` and differ in `stable_id_ordinal`. It finds the same content under another handle, for example after a drawing was rebuilt; `diff` itself compares by handle.

## Is the file complete?

`diagnostics.entity_count` is the length of `entities`. AutoCAD counts model and paper space on its own, and `coverage.match` is true when both numbers agree.

If AutoCAD could not read an entity completely, its handle is in `coverage.incomplete_entities`, and `inspect` answers `partial` or `error` with the reason. `coverage.sections_skipped` lists what is never written: `groups`, `materials` and `plot_settings`.

## Tables for `query`

The first question writes `dwg_graph_ir.sqlite` next to the JSON, or `dwg_graph_ir.json.sqlite` when a file of that name is already there and is not such a store. List the tables with `SELECT name FROM sqlite_master`. `entities` has `handle`, `class`, `dxf_name`, `layer`, `owner_handle`, `space`, `geometry_kind`, `bbox_min_x`, `bbox_min_y`, `bbox_max_x`, `bbox_max_y` and `geometry_json`, which holds the whole `geometry`; `json_extract(geometry_json, '$.start')` reads from it, `'$.text'` gives the words of a text. Only `SELECT` is allowed.
