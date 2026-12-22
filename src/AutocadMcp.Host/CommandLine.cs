using System.Text.Json;
using System.Text.Json.Nodes;
using AutocadMcp.Ir;

namespace AutocadMcp.Host;

public enum Take { Text, Switch, Json, JsonFile, Position }

public sealed record Option(string Flag, string Arg, Take Take = Take.Text, bool Required = false, string[]? OneOf = null);

public sealed record Verb(string Name, string Tool, string Help, params Option[] Options)
{
    public Func<JsonObject, JsonObject?>? Before { get; init; }
    public Func<JsonObject, JsonObject>? After { get; init; }
}

public static class CommandLine
{
    static readonly Verb[] Verbs =
    [
        new("status", "cad.status", "version, capabilities and the state of this checkout",
            new("--schema-version", "schema_version", OneOf: ["1", "2"]), new("--expected-revision", "expected_revision"), new("--json", "", Take.Switch)),
        new("inspect", "cad.inspect_drawing", "read a drawing into dwg_graph_ir.json",
            new("--dwg", "dwg", Required: true), new("--out", "out", Required: true), new("--mode", "mode", OneOf: ["graph", "rich"]), new("--include-rich", "include_rich", Take.Switch)),
        new("query", "cad.query_entities", "read-only SQL over a drawing's IR",
            new("--ir", "ir", Required: true), new("--sql", "sql", Required: true)),
        new("get-entity", "cad.get_entity", "one entity by handle",
            new("--ir", "ir", Required: true), new("--handle", "handle", Required: true)),
        new("validate", "cad.validate_ir", "check an IR or a run folder",
            new("--ir", "ir"), new("--run-dir", "run_dir")) { Before = VerbShapes.Validate, After = VerbShapes.Report },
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

    public static async Task<int> Run(string[] args, Services services, TextWriter output, TextWriter errors, CancellationToken stop)
    {
        if (args is ["--help" or "-h" or "help"]) { output.WriteLine(Help()); return 0; }
        if (args is ["call", var name, .. var payload]) return await Print(name, Payload(payload), services, output, stop);
        if (args is [var first, .., "--help" or "-h"] && Verbs.Where(v => v.Name.Split(' ')[0] == first && (args.Length < 3 || !v.Name.Contains(' ') || v.Name.EndsWith(" " + args[1]))).Select(Describe).ToArray() is { Length: > 0 } described)
        {
            output.WriteLine(string.Join("\n\n", described));
            return 0;
        }
        var verb = Verbs.Where(v => v.Name.Split(' ') is var words && args.Length >= words.Length && words.SequenceEqual(args[..words.Length])).MaxBy(v => v.Name.Length);
        if (verb is null)
        {
            var problem = args.Length == 0 ? "the following arguments are required: command" : $"unknown command: {string.Join(' ', args.Take(2))}";
            errors.WriteLine($"{Help()}\nautocad-mcp: error: {problem}");
            return 2;
        }
        var rest = args[verb.Name.Split(' ').Length..];
        JsonObject given;
        try { given = rest is ["-"] or [['@', ..]] ? Payload(rest) : Read(verb, rest); }
        catch (BadCall e) { errors.WriteLine($"{Usage(verb)}\nautocad-mcp {verb.Name}: error: {e.Message}"); return 2; }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return Fail(verb.Name, e, output); }
        return await Print(verb.Tool, given, services, output, stop, verb);
    }

    static async Task<int> Print(string name, JsonObject given, Services services, TextWriter output, CancellationToken stop, Verb? verb = null)
    {
        var tool = Tools.Find(name);
        try
        {
            if (tool is null) throw new BadCall($"unknown tool: {name}");
            var answer = verb?.Before?.Invoke(given);
            if (answer is null)
            {
                answer = await tool.Answer(given, services, stop);
                if (verb?.After is { } shape) answer = shape(answer);
            }
            output.WriteLine(answer.ToJsonString(Json.Pretty));
            return (string?)answer["status"] == "error" ? 1 : 0;
        }
        catch (Exception e) when (e is not OperationCanceledException) { return Fail(verb?.Name ?? name, e, output); }
    }

    static int Fail(string command, Exception e, TextWriter output)
    {
        output.WriteLine(new JsonObject { ["schema"] = Names.Of("cadctl.error.v1"), ["status"] = "error", ["command"] = command.Split(' ')[0], ["reason"] = $"{e.GetType().Name}: {e.Message}" }.ToJsonString(Json.Pretty));
        return 1;
    }

    static JsonObject Payload(string[] rest) => rest switch
    {
        [] => [],
        ["-"] => Json.ParseObject(Console.In.ReadToEnd().TrimStart('\uFEFF')),
        [['@', .. var file]] => Json.ReadObject(file),
        [var text] => Json.ParseObject(text),
        _ => throw new BadCall("call takes a tool name and one JSON object, @file or -")
    };

    static JsonObject Read(Verb verb, string[] args)
    {
        var given = new JsonObject();
        var seen = new HashSet<Option>();
        for (var i = 0; i < args.Length; i++)
        {
            var (flag, inline) = args[i].StartsWith("--") && args[i].IndexOf('=') is > 0 and var at ? (args[i][..at], args[i][(at + 1)..]) : (args[i], null);
            var option = Array.Find(verb.Options, o => o.Take is Take.Position ? !flag.StartsWith("--") && !seen.Contains(o) : o.Flag == flag) ?? throw new BadCall($"unrecognized arguments: {args[i]}");
            seen.Add(option);
            if (option.Take is Take.Switch) { if (option.Arg.Length > 0) given[option.Arg] = true; continue; }
            var text = option.Take is Take.Position ? args[i] : inline ?? (++i < args.Length ? args[i] : throw new BadCall($"argument {flag}: expected one argument"));
            if (option.OneOf is not null && !option.OneOf.Contains(text)) throw new BadCall($"argument {flag}: invalid choice: '{text}' (choose from {string.Join(", ", option.OneOf)})");
            given[option.Arg] = Value(verb, option, text);
        }
        var missing = verb.Options.Where(o => o.Required && !seen.Contains(o)).Select(o => o.Flag).ToArray();
        return missing.Length == 0 ? given : throw new BadCall($"the following arguments are required: {string.Join(", ", missing)}");
    }

    static JsonNode? Value(Verb verb, Option option, string text) => option.Take switch
    {
        Take.Json => Json.Parse(text),
        Take.JsonFile => Json.Parse(File.ReadAllText(text)),
        _ => Tools.Find(verb.Tool)!.Args.FirstOrDefault(a => a.Name == option.Arg)?.Kind switch
        {
            Kind.Whole => int.TryParse(text, out var n) ? n : throw new BadCall($"argument {option.Flag}: invalid int value: '{text}'"),
            Kind.Texts => new JsonArray([.. text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(t => JsonValue.Create(t))]),
            _ => text
        }
    };

    static string Usage(Verb verb) => $"usage: autocad-mcp {verb.Name} {string.Join(' ', verb.Options.Select(o => o.Required ? Shape(o) : $"[{Shape(o)}]"))}".TrimEnd();

    static string Shape(Option o) => o.Take is Take.Switch or Take.Position ? o.Flag : $"{o.Flag} {(o.OneOf is null ? o.Take switch { Take.Json => "JSON", Take.JsonFile => "FILE", _ => o.Arg.ToUpperInvariant() } : "{" + string.Join(',', o.OneOf) + "}")}";

    static string Describe(Verb verb) => $"{Usage(verb)}\n  {verb.Help}{string.Concat(verb.Options.Select(o => $"\n    {o.Flag,-22} {Tools.Find(verb.Tool)!.Args.FirstOrDefault(a => a.Name == o.Arg)?.Help}".TrimEnd()))}";

    static string Help() => $"""
        usage: autocad-mcp <command> [options]

          {"serve",-20} MCP server on standard input and output
          {"call",-20} call any tool: call <tool> <json | @file | ->
          {"",-20} every command below also takes its arguments as one JSON object: <command> <@file | ->
          {"",-20} and tells its options: <command> --help
        {string.Join('\n', Verbs.Select(v => $"  {v.Name,-20} {v.Help}"))}
        """;
}
