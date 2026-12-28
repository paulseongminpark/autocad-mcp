# Command templates

A command template runs one built-in AutoCAD command, such as `AUDIT` or `-PURGE`, on a copy of a drawing. You choose a template by name and fill in a few checked values. You never send command text.

The reason: AutoCAD executes any text that reaches its command line, including `OPEN`, `SAVE` and LISP code. The commands and their order are therefore written in a file in this repository, and a caller can only fill in the blanks. Operations that would take free command text, such as `command.invoke.sync`, are `blocked` in the registry on purpose.

```
autocad-mcp template --template-id maintenance.drawing.audit --dwg a.dwg --slots-json '{"fix_answer":"N"}'
```

The MCP tool is `cad.run_command_template`. An unknown `--template-id` answers with the list of templates. The blanks of each template, called slots, are in `config/command_templates/<template_id>.json`.

## What happens

1. The values are checked. Nothing starts when one is refused.
2. The drawing is copied into a new folder `command_template_...` under the runs folder.
3. The AutoCAD console opens the copy, runs the commands, saves the copy and quits. It has 120 seconds.
4. The console text and two counts, before and after, are held against what the template expects.

The answer names the changed copy in `staged_copy` and the console text in `stdout`. `original_unchanged` compares the SHA-256 of your drawing before and after. What the command reported is under `result.result.postconditions`:

```json
[
  { "kind": "tally", "matched": true, "values": { "errors_found": "0", "errors_fixed": "0" } },
  { "kind": "entity_count_probe", "before": 21747, "after": 21747, "unchanged": true }
]
```

The copy is saved for every template, also when its `write_mode` is `read`.

## Answers

| Status | `error.code` | When |
|---|---|---|
| `ok` | | the command ran and every expectation holds |
| `partial` | `COMMAND_INCOMPLETE` | the command still asked for input when the template had no more answers |
| `partial` | `UNKNOWN_COMMAND` | this AutoCAD does not know the command |
| `partial` | `POSTCONDITION_FAILED` | the command ran, and an expected message or count was not there |
| `partial` | `ROUTE_NONZERO_EXIT` | the console ended with an error code |
| `blocked` | `ATTENDED_ONLY_TEMPLATE` | the template has `headless_safe: false`: it needs a person at an AutoCAD window |
| `blocked` | `PRECONDITION_FAILED` | the drawing is not there |
| `blocked` | `MISSING_ARG`, `UNKNOWN_ARG`, `VALIDATION_ERROR`, `INJECTION_REJECTED` | a value is missing, not a slot, out of range, or has a quote, semicolon, parenthesis or control character |
| `unavailable` | `HOST_UNAVAILABLE` | no AutoCAD was found |
| `error` | `ACCORECONSOLE_TIMEOUT`, `ORIGINAL_MUTATED` | the console was stopped after 120 seconds, or your drawing changed meanwhile |
| `error` | `INVALID_TEMPLATE_REGISTRY` | a template file is wrong; no template runs until it is fixed |
| `not_found` | | there is no such template |

The shipped templates work in every language of AutoCAD. Commands and options are typed with `_` in front, which is AutoCAD's sign for the English name, and results are read as numbers, not as words. One value is Korean only: the name of the first thing `maintenance.drawing.purge` deleted. In another language that value is missing and the status is still `ok`.

## Adding a template

Add `config/command_templates/<template_id>.json`. The file name must equal `template_id`.

```json
{
  "template_id": "maintenance.drawing.audit",
  "summary": "Run AUDIT on the copy.",
  "headless_safe": true,
  "write_mode": { "default": "write_copy", "allowed": ["read", "write_copy"] },
  "command_sequence": [ { "literal": "_AUDIT" }, { "slot": "fix_answer" } ],
  "slots": { "fix_answer": { "type": "enum", "values": ["Y", "N"], "default": "Y" } },
  "postconditions": [ { "kind": "entity_count_probe", "expect_unchanged": true } ]
}
```

`command_sequence` is one console line per entry, either fixed text or a slot. Write the English name of a command or an option with `_` in front: `_AUDIT`, `_L`. The console is asked to save and quit after the last one, so do not write that.

| Slot type | Accepts |
|---|---|
| `enum` | one of `values`, which are options of the command; `_` is put in front when it is typed |
| `int_range`, `float_range` | a number from `min` to `max` |
| `point2` | `"x,y"` |
| `name_token` | a name of letters, digits, `-` and `_` |
| `handle` | the handle of an entity in the drawing |
| `staged_path` | nothing: the program fills in the path of the copy |

| Postcondition | Holds when |
|---|---|
| `tally` | the last line of the command with as many whole numbers as `bind` has names tells a total and its parts, the largest first; the numbers are returned under those names |
| `regex_capture` | the console text matches `pattern`; the groups are returned under the names in `bind`; `locale` names the language; only with `required: true` is a missing match a failure |
| `entity_count_probe` | with `expect_unchanged` or `expect_increase`, the number of model space entities stayed or grew; with neither, the counts are only reported |

`makes_entity: true` also checks that the command made a new entity.

A template with `headless_safe: false` is refused. This tries it on copies of a drawing and sets `headless_safe: true` when the command changed the copy and left the original alone:

```
python lab/certify_headless_safe.py --templates my.template --dwg D:\work\a.dwg --out-dir D:\work\tried --timeout-sec 120 --apply
```
