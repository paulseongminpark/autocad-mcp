# The router

The router does two things the other commands do not. It reads files that are not drawings (DXF, IFC, STEP, meshes, point clouds, maps, PDF, images) with Python libraries. And it is the only way to replace an original drawing or to change a drawing that is open in an AutoCAD window.

```
autocad-mcp router -Action run -Intent dwg -InputPath D:\work\a.dwg
```

`tools\autocad-router.ps1` takes the same parameters and does the same.

You say what you want with `-Intent`, and the router picks the route, which is the engine that does the work. `-Route <id>` picks one yourself.

| `-Action` | Does |
|---|---|
| `status` | lists the routes and whether what each needs is installed |
| `select`, `explain` | says which route an intent leads to, without running it |
| `run` | runs it |
| `run-native-batch` | runs a list of reading operations on one drawing |
| `run-native-write-batch` | runs a list of writing operations and saves once, **into the drawing you name** |

The routes, their intents and what each can do are in `config/autocad_router_capabilities.json`, and an intent it does not know answers with the list of known ones. If a route is not available, the router takes the next one in its `fallback_to` list and says so in `selection.fell_back`.

## The answer

```json
{ "status": "PASS", "executed_route": "mesh_analysis",
  "execution": { "engine_exit_code": 0,
    "engine_output": { "status": "ok", "vertices": 8, "faces": 12, "is_watertight": true, "volume": 1.0 } } }
```

`status` is `PASS`, `ROUTE_NONZERO` when the work failed, or `UNAVAILABLE` when nothing that could do it is installed. What went wrong is in `engine_output`. The exit code of the program is 0 in all three cases, so read `status`. It is 1 when the call itself is wrong: an unknown parameter, route or intent.

## Drawings

Without `-Script`, `-Operation` or `-JobPath`, the router lists the entities of model space in `extract.json` and returns the counts. Every entity is one flat record with its type, layer, box and shape (`schemas/dwg_geometry_extract.schema.json`). When AutoCAD could not read one of them completely, `status` in `engine_output` is `partial` and `incomplete_entities` has its handle. `inspect` reads much more, and writes the same `extract.json` unless you give it `--include-rich`.

`-Operation inspect.layers` runs one operation. When it has arguments, write a job file:

```json
{ "operation": "write.layer.create", "args": { "name": "TEST" } }
```

```
autocad-mcp router -Action run -Intent dwg -InputPath D:\work\a.dwg -JobPath D:\work\job.json -WriteMode write_copy
```

The answer can have `associations_lost` and `warnings`, which [MCP_TOOL_CONTRACT.md](MCP_TOOL_CONTRACT.md) explains. In a batch the `warnings` of an operation are in its row of `results`, and those of the whole batch beside `results`.

`-Script job.scr` runs an AutoCAD script instead. It must answer every prompt itself and must contain `_.QSAVE` if the result is to be kept. It works in the folder of the drawing it runs on, and it may load LISP files and programs from any folder. Everything the console printed is in the file named by `stdout_file`. Read it: AutoCAD goes on after a misspelled command, and `PASS` says only that the console ended normally. A script has 2 minutes on a copy and 40 minutes on the original; `-ScriptTimeoutMs` sets another limit.

`-WriteMode` decides what happens to the result:

| `-WriteMode` | Job | Script |
|---|---|---|
| `read` (default) | nothing is saved, also for a writing operation | runs on a copy, named in `staged_input` |
| `write_copy` | saved as a new drawing, named in `input` | the same |
| `write_original` | the original is replaced | runs on the original itself |
| `live_edit` with `-HostMode full_autocad` | the open drawing changes and is not saved | the commands are sent to the open drawing |
| `live_edit` without it | the same as `write_copy` | the commands are sent to the open drawing |

`-Intent write_original` chooses `write_original` by itself. `-Intent active_document` chooses `live_edit` and works in the open window. A `-WriteMode` that you give goes before the intent: with `write_copy` the work is done on a copy of the file, and the open drawing stays as it is.

**`write_original`** with a job makes the new drawing next to the original, opens it once to see that it is whole, and then puts it in the place of the original in one step. The original becomes `<name>.<time>.bak`, and the drawing keeps its permissions. The new drawing has the AutoCAD 2018 format (`AC1032`), whatever format the original had. If a step fails, the original stays as it was: `ORIGINAL_NOT_WRITABLE` when another program or another job has it, `INPUT_NOT_READABLE` when it cannot even be read, `ORIGINAL_NOT_REPLACED` with the reason otherwise, for example that somebody saved the drawing in the meantime. The backup is never deleted for you.

A script runs on the original itself, because it may use the name and the folder of the drawing. It starts only after AutoCAD has opened the drawing, so that nobody else can change it, and after the backup was made. When the script fails, takes too long or leaves a drawing that cannot be opened, the original is put back as it was. If that is impossible, the answer is `ORIGINAL_NOT_RESTORED` and names the backup.

A new drawing that did not take the place of the original is not deleted; `set_aside` names it.

## A drawing open in a window

`-HostMode full_autocad` works in the AutoCAD window that is already running; the router does not start one. Give `-InputPath` as well, and it refuses when another drawing is in front.

```
autocad-mcp router -Action run -Intent active_document -InputPath D:\work\a.dwg -JobPath D:\work\job.json -HostMode full_autocad
```

| `engine_output.status` | Meaning |
|---|---|
| `NO_ACTIVE_AUTOCAD`, `NO_ACTIVE_DOCUMENT` | no window, or no drawing in it |
| `ACTIVE_DOCUMENT_MISMATCH` | another drawing is in front |
| `FULL_AUTOCAD_BUSY_BEFORE_SEND` | a command is running; finish or cancel it |
| `WRITE_MODE_UNSUPPORTED` | a writing operation needs `-WriteMode live_edit` here, and a script takes no other `-WriteMode` |
| `NO_ENGINE_FOR_AUTOCAD` | there is no engine for the AutoCAD version of this window |
| `command_sent_async` | a script was sent. AutoCAD runs it on its own, and the router does not know how it ends |

A changed drawing is not saved; that is left to the person at the window.

A window keeps the engine it loaded first until AutoCAD is closed. After an update the answer therefore has `restart_autocad`, which names the engine that is still running.

## Many operations at once

```
autocad-mcp router -Action run-native-batch -InputPath D:\work\a.dwg -OpListPath D:\work\ops.json
autocad-mcp router -Action run-native-write-batch -InputPath D:\work\copy.dwg -JobListPath D:\work\jobs.json
```

`ops.json` is a list of operation names, or of `{"operation": ..., "args": ...}`. The drawing is opened once. A failed operation does not stop the others; the answer is then `COMPLETED_WITH_ERRORS`. What each operation returned is in its `result_file`.

`jobs.json` is a list of `{"index": 0, "job_file": "D:\\work\\b1.json", "result_file": "D:\\work\\r1.json"}`, where each job file has the form shown above. A `result_file` may be new or an earlier result; any other file is refused. **The result is saved into the file given as `-InputPath`, without asking for `write_original`, so give a copy.** What it held before is kept in the file named by `before_dwg`. `associations_lost` lists the hatches, dimensions and leaders that no longer follow the objects they were tied to. At the first failure the batch stops, saves nothing and answers `PARTIAL` or `FAILED`.

## Other files

These need Python and the packages in `requirements-full.txt`; `install.ps1 -Full` installs them. `status` names what is missing.

| Intent | Reads | Gives |
|---|---|---|
| `dxf` | DXF | entity counts, layers, length of all lines |
| `ifc` | IFC | schema and element counts |
| `step` | STEP, BREP | solids, faces, edges, volume, size |
| `mesh` | STL, OBJ, PLY | vertices, faces, whether it is closed, volume |
| `las` | LAS, LAZ, PLY, PCD | point count and size |
| `geo` | SHP, GeoJSON, GPKG | feature count, fields, coordinate system |
| `pdf`, `svg` | PDF, SVG | paths and lengths |
| `raster` | two images, `-InputPath` and `-InputPath2` | their similarity, `ssim`, where 1.0 is identical |
| `parametric` | nothing | writes a sample box to `-Out` as STEP, STL or SVG |
| `libredwg` | DWG without AutoCAD | the drawing as JSON and as DXF, in the run folder |

`parametric` makes a box of 20 × 10 × 5. For another size call the script itself: `python tools/run_route.py --route parametric_rebuild --out box.step --p-len 30 --p-wid 12 --p-hgt 6`.

`libredwg` uses `dwgread` of LibreDWG as a separate program. LibreDWG has the GPL licence, so do not link it into this program or ship it with it.
