# The MCP server

`autocad-mcp serve` speaks MCP over standard input and output. `INSTALL.md` shows how to register it. The tools, their arguments and what each does are in the server's own `tools/list`; this page says what holds for all of them.

## Answers

Every call returns the same JSON twice, as text and in `structuredContent`:

```json
{ "ok": true, "result": { "schema": "autocad_mcp.cadctl.query.v1", "status": "error", "reason": "not authorized" } }
```

`ok: true` means only that the tool ran and has an answer. Whether the work was done is in `result.status`, as in this refused SQL statement. The usual values:

| `result.status` | Meaning |
|---|---|
| `ok` | done |
| `partial` | done in part; `reason` says what is missing |
| `blocked` | refused before anything was done; `reason` says why |
| `not_found`, `not_implemented`, `unavailable` | there is no such thing, this program does not do it, or something it needs is not installed |
| `error` | it was tried and failed |

A few tools use a word of their own: `validate_ir` answers `pass` or `fail`, and `inspect_display_membership` answers `PASS`.

`ok: false` comes with `isError: true` and one line in `error`. It means the call itself was wrong: an unknown tool, a missing argument or an argument of the wrong type.

```json
{ "ok": false, "status": "error", "error": "missing required args: handle" }
```

## Arguments

- `null` is the same as leaving the argument out.
- An argument name the tool does not know is refused, and the message lists the ones it takes. The same holds inside `args` of `cad.run_operation` and inside a patch.
- Older names such as `dwg_path`, `ir_path` and `out_dir` still work, although `tools/list` does not show them.
- Give full paths. A relative path starts from the folder in which the client started the server.
- `cad.run_operation` without `out` makes a new folder under the runs folder and names it in `out_dir`.

## What the tools may change

The original drawing is only read. A tool that changes something saves a new drawing in the output folder and gives its path. Only the router can replace an original or edit a drawing that is open in a window, and it is a command, not a tool: see [AUTO_CAD_ROUTER_AGENT_CONTRACT.md](AUTO_CAD_ROUTER_AGENT_CONTRACT.md).

`cad.run_operation` runs one operation of the registry on one drawing:

```json
{ "op_id": "write.layer.create", "dwg": "D:\\work\\a.dwg", "out": "D:\\work\\a-new", "args": { "name": "TEST" } }
```

```json
{ "status": "ok", "write_mode": "write_copy", "executed": true,
  "result": { "created": true, "name": "TEST", "layers_after": 4 },
  "staged_result": "D:\\work\\a-new\\a.dwg", "original_unchanged": true }
```

The result is in the answer up to 1 MB. A larger one is only in the file named by `result_ref`. `cad.registry_list` names the operations, and `cad.registry_explain` gives the arguments of one and whether it needs an AutoCAD window. Operations that need a window answer `HOST_UNAVAILABLE` here; run them with the router.

Hatches, dimensions and leaders that are tied to other objects follow them when they change, as they do in a window. `associations_lost` lists the handles of those that AutoCAD could not keep tied, for example a hatch whose boundary is no longer closed. They stay in the drawing and no longer follow. A gap in a boundary counts as closed when nobody could see it: when it is under one pixel on a screen that shows the whole hatch. A copy is tied only to what was copied with it, as with `COPY` in AutoCAD.

Move a wall with `modify.entity.stretch`, not with `modify.entity.transform`. Walls that meet end to end are separate lines, so a line that moves alone leaves gaps, the rooms beside it open, and their hatches let go. `stretch` works like `STRETCH` in AutoCAD: give a rectangle around the wall, and every end and corner inside it moves, while what is wholly inside moves whole:

```json
{ "op_id": "modify.entity.stretch", "dwg": "D:\\work\\a.dwg", "args": { "window": [[5900, -100], [6100, 10100]], "translate": [-400, 0] } }
```

It answers with the handles that `moved`, that were `stretched`, and that it left because their layer is `locked`. Objects that do not show are left too. `handles` limits it to the objects you name.

`warnings` lists what AutoCAD did not find or complained about while it went on, for example a linetype that is neither in the drawing nor in `acad.lin`. The operation was still carried out, with what the drawing has. It also says when the AutoCAD console ended in the middle of the work and a new one did it again, and it names each property to which AutoCAD gave another value than `automate.property.set` answered, when it closed the object or saved the drawing.

A number must be from -1e15 to 1e15, because AutoCAD cannot open a drawing with larger ones. A handle must name an object of the kind that is asked for.

`transform.database.dxf_out`, `save_as` and `save_as_simple` write the file you name in `args.out`. It must be a full path to a file that does not exist, in a folder that does.

## Labels of PQ Label

The `pq_label.*` operations read and write the labels that PQ Label keeps on objects, as user text that Rhino reads: a class, its kind (`THING` for what is counted one by one, `STUFF` for the rest) and an instance id. Find the objects with `cad.query_entities`, label them with `pq_label.class.set`, and check the drawing with `pq_label.validate`:

```json
{ "op_id": "pq_label.class.set", "dwg": "D:\\work\\a.dwg", "args": { "handles": ["27A"], "class_id": "WALL", "class_kind": "STUFF" } }
```

Each change makes a new drawing, so give `staged_result` as the `dwg` of the next one. A block is labelled through what is in it, which changes its other placements too; that needs `"allow_shared_definitions": true`. Replacing a class needs `"overwrite": true`. `STUFF` carries no instance id. `pq_label.inventory`, and the class and instance checks of `pq_label.validate`, cover the current space, not every layout.

## Python scripts

`tools/cadctl.py` offers the same functions to Python. `Cad().query(ir, sql)` and the others start `autocad-mcp.exe` and return the `result` part. It needs no Python packages.
