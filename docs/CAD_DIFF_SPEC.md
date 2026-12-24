# Comparing two drawings

`diff` compares two IR files, the `dwg_graph_ir.json` that `inspect` writes for a drawing ([DWG_GRAPH_IR_SPEC.md](DWG_GRAPH_IR_SPEC.md)). It reads only those files and starts no AutoCAD. The MCP tool is `cad.diff_before_after`. A patch runs the same comparison by itself.

```
autocad-mcp diff --before before/dwg_graph_ir.json --after after/dwg_graph_ir.json --out folder
```

With `--out` the answer is also written to `cad_diff.json` there, and `diff_ref` names the file. A file that is not an IR answers `status: "error"`.

## What is matched

Entities are matched by `handle`, the id AutoCAD gives each object and keeps for the life of the drawing. There is no matching by position. If a program rewrote the drawing and gave out new handles, the answer is everything removed and everything added.

An entity without a handle cannot be matched. It is counted in `diagnostics.unjoinable_before` or `unjoinable_after` and named in `diagnostics.warnings`. When two entities share a handle, the later one is kept and a warning says so.

`changed_handles` and the counts in `summary` are about model space. Changes in paper space are listed the same way in `paperspace_changes`, and changes inside block definitions in `block_changes`.

## What counts as changed

An entity is `modified` when one of these differs: `layer`, `dxf_name`, `bbox`, `geometry`, `xdata`, `color_index`, `true_color`, `linetype`, `lineweight`, `visible`. A line end that moved from 100 to 100.000000001 is a change.

AutoCAD writes some things in another way when it saves a drawing. These do not count:

- the last digits of a number. Two numbers are the same when they agree in the first 14.
- the number in the name of a block that nobody named, such as `*U8` or `*D142`. The blocks are matched by handle.
- the font file of a text style, when the typeface is the same or only the case of the file name differs.

## The answer

```json
{
  "schema": "autocad_mcp.cad_diff.v1",
  "diff_id": "diff-9b6d91858478eb58",
  "changed_handles": [
    { "handle": "340", "change": "removed", "dxf_name": "POINT", "layer": "0" },
    { "handle": "27E", "change": "modified", "dxf_name": "LINE", "layer": "KINDS",
      "fields": [ { "field": "geometry", "before": {}, "after": {}, "changed_subfields": ["geometry.end"] } ] }
  ],
  "summary": { "added": 0, "removed": 1, "modified": 2, "unchanged": 60, "table_changes": 0, "paperspace_changes": 0, "block_changes": 0 }
}
```

(`before` and `after` hold the whole geometry; they are cut here.)

- `summary` also counts by entity type in `by_type`.
- `layer_changes`, `geometry_changes` and `bbox_changes` list the same modifications again, one list for each kind of change.
- `table_changes` lists layers, linetypes, styles, views, layouts, xrefs, dictionaries and other named records that were added, removed or modified. This is where a changed layer color shows.
- `block_changes` has one row for each block definition that differs: `a_total` and `b_total` entities before and after, and how many are `removed`, `added`, `modified` or the same (`diff0`). `missing_side` is `a` or `b` when only one drawing has the block. Entities of a block are matched by geometry, not by handle.
- `before_ref` and `after_ref` name the drawings, with their SHA-256.

The answer holds no time and no random value. The same two files always give the same bytes and the same `diff_id`.
