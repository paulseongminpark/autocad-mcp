# Notes on an entity

An anchor is a note, written as JSON, that is stored on one entity inside the drawing. It lets a reader of the drawing keep what it understood, for example "this line is a load-bearing wall", where the next reader finds it.

| Command | MCP tool | What it does |
|---|---|---|
| `anchor set --dwg a.dwg --handle 27E --body-json '{"kind":"wall"}' --author-agent me --out folder` | `cad.anchor_set` | writes the note in a new drawing |
| `anchor clear --dwg a.dwg --handle 27E --author-agent me --out folder` | `cad.anchor_clear` | removes the note, in a new drawing |
| `anchor get --ir folder/post/dwg_graph_ir.json --handle 27E` | `cad.anchor_get` | reads one note |
| `anchor list --ir folder/post/dwg_graph_ir.json` | `cad.anchor_list` | reads all notes |

Writing is an ordinary patch: your drawing stays as it is, the drawing with the note is `staged_output.dwg` in the `--out` folder, and the whole patch answer is in `patch_result` ([PATCH_ENGINE_SPEC.md](PATCH_ENGINE_SPEC.md)). Reading needs an IR file made from the drawing that has the note; it does not open the drawing.

An entity has one anchor. Setting it again replaces it. Tags are given through the MCP tool or as JSON input (`autocad-mcp call cad.anchor_set @file.json`), where `tags` is a list of strings.

## What comes back

```json
{
  "status": "ok",
  "handle": "27E",
  "anchor": {
    "schema_version": 1,
    "author_agent": "me",
    "timestamp": "2026-12-22T14:56:56.215402+00:00",
    "tags": [],
    "body": { "kind": "wall" },
    "tombstone": false
  }
}
```

| Status | When |
|---|---|
| `ok` | the anchor was read, or written and proven |
| `not_found` | no such entity, or it has no anchor |
| `malformed` | something is stored, but its length or checksum is wrong; `anchor list` puts these in `malformed` |
| `blocked` | the note is larger than 8192 bytes, or an input file is not there |
| `partial` | the entity does not exist, so nothing was saved |

Only entities placed in model space or paper space are searched, not the ones inside block definitions.

## How it is stored

The note is extended data, the small lists of values that AutoCAD lets any program attach to an entity under its own name. The name is `AUTOCAD_MCP_ANCHOR`. An older name, `ARIADNE_ANCHOR`, is still read, and is removed whenever the anchor is set or cleared. Data of other programs on the same entity is not touched.

The first value is a header, the rest is the note as base64 in pieces of at most 250 characters:

```
ANCHOR1|n=1|len=161|sha256=9eec25c0...
eyJhdXRob3JfYWdlbnQiOiJ0ZXN0ZXIi...
```

`n` counts the pieces, `len` and `sha256` belong to the decoded bytes. They are checked on every read, so a damaged note is reported and never returned. `tombstone: true` marks a note that an older program cleared; it counts as not there.
