using System.Text.Json.Nodes;

namespace AutocadMcp.Host;

public enum Take { Text, Switch, Json, JsonFile, Position }

public sealed record Option(string Flag, string Arg, Take Take = Take.Text, bool Required = false, string[]? OneOf = null)
{
    public string Shape => Take is Take.Switch or Take.Position ? Flag : $"{Flag} {(OneOf is null ? Take switch { Take.Json => "JSON", Take.JsonFile => "FILE", _ => Arg.ToUpperInvariant() } : "{" + string.Join(',', OneOf) + "}")}";
}

public sealed record Verb(string Name, string Tool, string Help, params Option[] Options)
{
    public Func<JsonObject, JsonObject?>? Before { get; init; }
    public Func<JsonObject, JsonObject>? After { get; init; }

    public string Usage => $"usage: autocad-mcp {Name} {string.Join(' ', Options.Select(o => o.Required ? o.Shape : $"[{o.Shape}]"))}".TrimEnd();

    public string Describe() => $"{Usage}\n  {Help}{string.Concat(Options.Select(o => $"\n    {o.Flag,-22} {Tools.Find(Tool)!.Args.FirstOrDefault(a => a.Name == o.Arg)?.Help}".TrimEnd()))}";
}

public static class Verbs
{
    public static readonly Verb[] All =
    [
        new("status", "cad.status", "version, capabilities and the state of this checkout",
            new("--schema-version", "schema_version", OneOf: ["1", "2"]), new("--expected-revision", "expected_revision"), new("--json", "", Take.Switch)),
        new("inspect", "cad.inspect_drawing", "read a drawing into dwg_graph_ir.json",
            new("--dwg", "dwg", Required: true), new("--out", "out", Required: true), new("--mode", "mode", OneOf: ["graph", "rich"]), new("--include-rich", "include_rich", Take.Switch)),
        new("query", "cad.query_entities", "read-only SQL over a drawing's IR",
            new("--ir", "ir", Required: true), new("--sql", "sql", Required: true)),
        new("get-entity", "cad.get_entity", "one entity by handle",
            new("--ir", "ir", Required: true), new("--handle", "handle", Required: true)),
        new("validate", "cad.validate_ir", "check an IR, a run folder, a patch or a diff",
            new("--ir", "ir"), new("--run-dir", "run_dir"), new("--patch", "patch"), new("--diff", "diff")) { Before = VerbShapes.Validate, After = VerbShapes.Report },
        new("registry list", "cad.registry_list", "every operation", new Option("--family", "family"), new Option("--prefix", "prefix")),
        new("registry coverage", "cad.registry_status", "operation counts by family and status"),
        new("registry explain", "cad.registry_explain", "the record of one operation", new Option("op_id", "op_id", Take.Position, true)),
        new("registry sync", "cad.registry_sync", "rewrite config/operations.json from what the engine declares", new Option("--check", "check", Take.Switch)),
        new("patch dry-run", "cad.patch_dry_run", "check and plan a patch without running it",
            new("--patch", "patch", Take.JsonFile), new("--patch-file", "patch", Take.JsonFile), new("--patch-json", "patch", Take.Json), new("--dwg", "dwg"), new("--out", "out")) { Before = VerbShapes.DryRun },
        new("patch apply-staged", "cad.patch_apply_staged", "apply a patch to a new file; the original is never written",
            new("--dwg", "dwg_path", Required: true), new("--patch", "patch", Take.JsonFile, true), new("--out", "out_dir", Required: true), new("--batch-json", "batch", Take.Json)),
        new("diff", "cad.diff_before_after", "what changed between two IRs",
            new("--pre-ir", "pre_ir"), new("--before", "pre_ir"), new("--post-ir", "post_ir"), new("--after", "post_ir"), new("--out", "out")) { Before = VerbShapes.Diff },
        new("visual", "cad.visual_report", "draw an IR, or what changed between two",
            new("--source-ref", "source_ref", Required: true), new("--post-ir", "post_ir"), new("--kind", "kind"), new("--artifact-id", "artifact_id"), new("--out-dir", "out_dir"), new("--route", "route"),
            new("--highlight-handles", "highlight_handles")),
        new("live status", "cad.live_status", "whether a running AutoCAD window is attached"),
        new("run", "cad.run_operation", "run one operation",
            new("--op", "op_id", Required: true), new("--dwg", "dwg"), new("--out", "out"), new("--write-mode", "write_mode"), new("--args-json", "args", Take.Json)),
        new("anchor set", "cad.anchor_set", "write a semantic anchor to a new file",
            new("--dwg", "dwg", Required: true), new("--handle", "handle", Required: true), new("--body-json", "body", Take.Json, true), new("--author-agent", "author_agent", Required: true), new("--out", "out", Required: true)),
        new("anchor clear", "cad.anchor_clear", "clear a semantic anchor in a new file",
            new("--dwg", "dwg", Required: true), new("--handle", "handle", Required: true), new("--author-agent", "author_agent", Required: true), new("--out", "out", Required: true)),
        new("anchor get", "cad.anchor_get", "read one semantic anchor", new("--ir", "ir", Required: true), new("--handle", "handle", Required: true)),
        new("anchor list", "cad.anchor_list", "read every semantic anchor", new Option("--ir", "ir", Required: true)),
        new("template", "cad.run_command_template", "run a prepared AutoCAD command",
            new("--template-id", "template_id", Required: true), new("--dwg", "dwg", Required: true), new("--slots-json", "slots", Take.Json)) { Before = VerbShapes.Template },
        new("membership", "cad.inspect_display_membership", "which displayed segments belong to the target layers",
            new("--dwg", "dwg", Required: true), new("--target-layers-json", "target_layers", Take.Json, true), new("--out", "out"), new("--geometry-scope", "geometry_scope"), new("--timeout", "timeout"))
    ];
}
