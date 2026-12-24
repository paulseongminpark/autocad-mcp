# Patches

A patch is a JSON document that lists changes to one drawing. The program never applies it to the drawing you name. It writes a new drawing with the changes, then compares the two and checks the result.

Two commands use it. Each is also an MCP tool.

| Command | MCP tool | What it does |
|---|---|---|
| `patch dry-run --patch p.json` | `cad.patch_dry_run` | checks and plans, starts no AutoCAD |
| `patch apply-staged --patch p.json --dwg a.dwg --out folder` | `cad.patch_apply_staged` | applies the patch and proves the result |

## A patch

```json
{
  "schema": "autocad_mcp.cad_patch.v1",
  "patch_id": "line-1",
  "target_dwg": { "staged_path": "staged.dwg" },
  "operations": [
    { "operation": "create_layer", "args": { "name": "A-NOTE", "color_index": 3 } },
    { "operation": "create_line", "step_id": "l1", "args": { "start": [0, 0, 0], "end": [100, 0, 0], "layer": "A-NOTE" } },
    { "operation": "set_layer", "args": { "handle": { "$handle": "l1" }, "layer": "0" } }
  ],
  "postconditions": [ { "subject": "entity_count", "op": "delta_eq", "value": 1 } ],
  "policy": { "staged_copy": true }
}
```

- `schema`, `patch_id`, `target_dwg.staged_path`, `operations` and `policy.staged_copy: true` are required. `staged_path` only has to differ from `target_dwg.original_path`. The changed drawing always goes to the `--out` folder.
- Operations run in the order written. To see every operation name, send an unknown one to `patch apply-staged`: the refusal lists them. Arguments an operation does not take are refused, and the message lists the ones it takes.
- A patch cannot change the words of a text. `autocad-mcp run --op automate.property.set` can, with `{"handle": "27E", "property": "TextString", "value": "new"}`, or `Contents` for an mtext. `inspect.entity.properties` lists the properties of an entity.
- `{"$handle": "<step_id>"}` stands for the handle of the entity that an earlier operation makes.
- An operation may carry `source: {"handle": "..."}`, the handle of the entity it copies. `handle_map.json` then pairs old and new handles, and `relink_hatch_assoc` uses the pairs.
- `policy.write_mode` may be `write_copy` or absent. `write_original` and `live_edit` are refused.
- `policy.stop_on_error: false` goes on after an operation that failed and saves the ones that worked. Without it, one failure means nothing is saved.
- `policy.atomic: true` is stricter: nothing is saved when an operation fails, whatever `stop_on_error` says, and nothing is applied when an operation name is unknown.
- `policy.dry_run: true` makes `patch apply-staged` answer with the plan and apply nothing.

## Conditions

`preconditions` are checked before anything is applied, `postconditions` after. A patch without `postconditions` is refused. Each condition has `subject`, `op` and `value`.

| Subject | Ops |
|---|---|
| `entity_count`, `entity_count_by_type.<TYPE>`, `block_count` | `eq ne gt ge lt le exists not_exists`; in postconditions also `delta_eq`, `delta_ge` |
| `handle_exists`, `layer_exists`, `linetype_exists`, `textstyle_exists`, `dimstyle_exists`, `block_exists`, `ucs_exists`, `view_exists`, `vport_exists` | `exists`, `not_exists`; `value` is the name or handle |

## The plan

`patch dry-run` answers with `status` `planned` or `rejected`, the schema errors, the three guards (`require_staged_copy`, `reject_write_original_by_default`, `require_validation`), a risk (`low`, `medium`, `high`, `blocked`) and `planned_ops`. Each planned operation names the engine operation that carries it in `registry_op`. When the engine receives other arguments than you wrote, they are in `engine_args`.

## The result

All operations run in one AutoCAD session and are saved once, at the end. If one of them fails, nothing is saved, unless the patch has `stop_on_error: false`.

| Status | Meaning |
|---|---|
| `ok` | applied, saved, and every condition that could be checked holds |
| `partial` | an operation failed, or the drawing was saved but a postcondition failed or an unknown operation was left out |
| `planned` | the patch has `dry_run: true` |
| `blocked` | refused before anything ran: schema, guard, precondition or missing drawing |
| `not_implemented` | no operation in the patch is known |
| `error` | the AutoCAD console failed, for example `CONSOLE_DID_NOT_START` |

`reason` says which case it was:

```
"status": "partial",
"reason": "operation [1] set_layer (modify.entity.common) failed, nothing was saved: ENTITY_NOT_FOUND: no object for handle ZZZZ"
```

`failed_op` is the operation that stopped the patch. A patch that goes on after a failure and is saved has `failed_ops` instead, with every operation that was left out. An operation that AutoCAD carried out with a complaint has `warnings` in its row, and `warnings` of the answer says what holds for the whole patch. `associations_lost` lists the hatches, dimensions and leaders that are no longer tied to the objects they followed.

`status` answers whether the patch did what it said. `validation_status` is the verdict of the gates in [VALIDATION_SPEC.md](VALIDATION_SPEC.md).

The output folder holds:

```
patch.json              the patch as given
staged_output.dwg       the changed drawing
pre/  post/             dwg_graph_ir.json before and after
cad_diff.json           what changed
validation_report.json  the gates
handle_map.json         old handle to new handle
journal.json            every step, the conditions, and the SHA-256 of the original before and after
result.json             the answer
```

`staged_output.dwg` is saved in the AutoCAD 2018 format (`AC1032`), whatever format the original has, because an older format cannot hold everything. To hand it to an older AutoCAD, save it there as the older format. AutoCAD computes AEC objects, such as walls and stairs of AutoCAD Architecture, anew when it saves, so `cad_diff.json` can name some that the patch did not touch.

Calling again with the same patch, drawing and folder does not apply it twice: the answer is the earlier one with `already_applied: true`.

## Large patches

`--batch-json` (MCP: `batch`) takes options. `{"enabled": true}` skips the reading before and after, which is what takes long on a large drawing. Then there is no diff and no validation report. A patch with `preconditions` is still read before, because they decide whether it may be applied. The `postconditions` are `not_evaluated`.

| Option | Meaning |
|---|---|
| `enabled` | makes both inspects default to `skip`; without it the inspects are always `full` and `batch_timeout_ms` is ignored |
| `pre_inspect`, `post_inspect` | `skip` or `full` |
| `resume` | `false` applies again and keeps the earlier drawing under another name |
| `batch_timeout_ms` | time limit for each of the three jobs: read the drawing, change and save it, read the result |
| `max_ops_per_batch` | accepted, has no effect: there is always one session |
