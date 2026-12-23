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
- An argument name the tool does not know is ignored, so check the spelling when an option seems to do nothing. The arguments inside `args` of `cad.run_operation` and inside a patch are checked, and an unknown one is refused.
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

The result is in the answer up to 1 MB. A larger one is only in the file named by `result_ref`. `cad.registry_explain` gives the arguments of an operation and whether it needs an AutoCAD window. Operations that need a window answer `HOST_UNAVAILABLE` here; run them with the router.

Hatches, dimensions and leaders that are tied to other objects follow them when they change, as they do in a window. `associations_lost` lists the handles of those that AutoCAD could not keep tied, for example a hatch whose boundary is no longer closed. They stay in the drawing and no longer follow.

`transform.database.dxf_out`, `save_as` and `save_as_simple` write the file you name in `args.out`. It must be a full path to a file that does not exist, in a folder that does.

## Python scripts

`tools/cadctl.py` offers the same functions to Python. `Cad().query(ir, sql)` and the others start `autocad-mcp.exe` and return the `result` part. It needs no Python packages.
