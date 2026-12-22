# Pictures

`visual` draws the entities of an IR file, the `dwg_graph_ir.json` that `inspect` writes. AutoCAD is not involved. The picture shows what was read out of the drawing, not what AutoCAD would print. The MCP tool is `cad.visual_report`.

```
autocad-mcp visual --source-ref a/dwg_graph_ir.json --out-dir pictures
autocad-mcp visual --source-ref pre/dwg_graph_ir.json --post-ir post/dwg_graph_ir.json --kind diff_overlay --out-dir pictures
```

`--kind` is `png` (the default), `jpg`, `svg`, `pdf` or `diff_overlay`. Without `--out-dir` the files go to a new folder under the runs folder.

`--highlight-handles 27E,281` draws these entities in red: in the picture itself, or with `--post-ir` in the overlay, in place of what the diff found. The answer is `partial` when one of them is not in the picture.

## The files

| Role in `refs` | File | When |
|---|---|---|
| `before` | `before.png` (or `.jpg`, `.svg`, `.pdf`) | always |
| `after` | `after.png` | with `--post-ir` |
| `overlay` | `overlay.png`, the later drawing with every added or modified entity in red | with `--post-ir` |
| `vector` | the same pictures as `.svg` | always, next to another format |
| `diff` | `cad_diff.json` | with `--post-ir` |

Each entry has the path, `byte_size` and `sha256`. `width` and `height` give the size of the picture. `diagnostics` says how many entities the file has, how many marks were drawn and how many entities are highlighted.

| Status | When |
|---|---|
| `ok` | the files were written |
| `blocked` | a source file is not there, or `diff_overlay` without `--post-ir` |
| `error` | the source is not an IR file |
| `not_implemented` | a kind or a `--route` that nothing here can draw; the only route is `ir_svg`, also called `ir` |

## What is drawn

| Entity | Drawn as |
|---|---|
| line, circle, arc | itself |
| polyline | straight lines between its vertices; an arc segment is not curved |
| text, mtext | its text, upright |
| block reference | a small cross and the block name at the insertion point, not the contents of the block |
| everything else | the rectangle of its bounding box |

An entity of the last row that has no bounding box is not drawn at all. In the IR that is the case for hatches, splines, images, rays and most other rare kinds. Compare `entity_count` with the picture before you take a gap for a missing entity. Colors, linetypes and layer states are not drawn. Model space and paper space are drawn on top of each other.

In the SVG each entity is a group that names its source:

```
<g class="ent" data-handle="27E" data-kind="line">
```

Highlighted entities have `class="hl"`. Coordinates inside the drawing group are drawing units. The same IR gives the same SVG bytes.
