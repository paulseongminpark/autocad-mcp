# Checking a result

`validate` checks that an IR file and the folder around it hold what they claim. It uses no AutoCAD and changes nothing. A patch runs the same checks and saves them as `validation_report.json`.

```
autocad-mcp validate --ir folder/dwg_graph_ir.json
autocad-mcp validate --ir patch/post/dwg_graph_ir.json --run-dir patch
autocad-mcp validate --patch patch.json
autocad-mcp validate --diff cad_diff.json
```

The MCP tool is `cad.validate_ir`. Without `--run-dir` the folder of the IR file is checked. For a patch, give the patch folder: that is where the diff, the patch and the journal are.

## Two statuses

The outer `status` says whether the check ran: `ok`, or `blocked` when the IR file is not there. The verdict is `report.status`. `cad.validate_ir` answers with the report alone, so there it is `status`.

With only `--patch` or `--diff` there is no drawing to check, and the verdict is `blocked`. Read the gates that ran.

| `report.status` | When |
|---|---|
| `fail` | a required gate failed |
| `blocked` | a required gate could not be checked |
| `partial` | a gate that is not required failed, or a gate was skipped for another reason than "nothing to check" |
| `pass` | everything else |

A gate is one yes-or-no check. Each has `id`, `status`, `required`, a `description`, and mostly `expected`, `actual` and `evidence_ref`, the file it looked at. `report.errors` repeats the failures in one line each:

```
"[entity_count_consistency] asserted entity_count=68 but len(entities)=67"
```

## The gates

For every IR:

| Gate | What must hold |
|---|---|
| `ir_schema_present` | the file is a drawing IR |
| `entity_count_consistency` | the stated entity count equals the number of entities in the file and the independent count |
| `required_artifacts_exist` | the folder has the files of an inspect run, or of a patch run |
| `no_original_write_evidence` | the drawing was read from a copy, or read in place and still has the same SHA-256 |
| `registry_status_consistency` | the operations every inspect needs are implemented |
| `no_fake_success` | no section is called complete that the file does not have, and the counts the engine gave are met |
| `run_folder_completeness` (not required) | the engine's answer or what it printed was kept |

When the folder holds a diff or a patch:

| Gate | What must hold |
|---|---|
| `cad_diff_schema` | the diff matches `schemas/cad_diff.v1.schema.json` |
| `diff_expected_changes` | the diff records at least one change |
| `no_unrelated_changes` | changed or deleted entities are ones the patch names; without named handles it only informs |
| `patch_policy` | the patch asks for a copy and does not target the original |
| `staged_copy_used` | the result is a new drawing |
| `journal_present` | the journal was written |
| `original_dwg_unchanged` | the original has the same SHA-256 before and after |
| `postconditions_met` | every postcondition of the patch holds |

Without a diff or patch these are `skipped` with `skip_benign: true`, which does not lower the verdict. `postconditions_met` then does not appear at all.

The gates are fixed rules. Only `validation_id` differs between two runs on the same files.
