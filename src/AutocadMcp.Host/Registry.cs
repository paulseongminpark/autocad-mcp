using System.Text.Json.Nodes;
using AutocadMcp.Ir;

namespace AutocadMcp.Host;

public static class Registry
{
    public static readonly Tool[] Tools =
    [
        new("cad.registry_status", "How many operations there are, by family and status.", [], Totals),
        new("cad.registry_explain", "The full record of one operation: arguments, what it needs, whether it writes. cad.registry_list names the operations.",
            [new("op_id", Kind.Text, "Operation id, for example inspect.database.graph.", true, Also: ["operation", "id"])], Explain),
        new("cad.registry_list", "The operations of cad.run_operation with family, status and write mode. With family or prefix each also has its summary; without either the answer is about 90 KB.",
        [
            new("family", Kind.Text, "Only this family, for example entities."),
            new("prefix", Kind.Text, "Only ids starting with this, for example inspect.")
        ], List)
    ];

    public static JsonObject Coverage(Home home)
    {
        var all = home.Operations.All;
        return new JsonObject
        {
            ["operation_count"] = all.Count,
            ["wired_count"] = all.Count(o => o.Status == "implemented"),
            ["computed_by_status"] = Tally(all.Select(o => o.Status)),
            ["computed_by_family"] = Tally(all.Select(o => o.Family)),
            ["computed_by_needs"] = Tally(all.Select(o => o.Needs)),
            ["unknown_count"] = all.Count(o => o.Status is not ("implemented" or "blocked")),
            ["consistent"] = all.All(o => Consistent(o, home))
        };
    }

    static bool Consistent(Operation o, Home home) =>
        o.Status is "implemented" or "blocked"
        && (o.Status != "blocked" || !string.IsNullOrEmpty(o.Reason))
        && (o.Tool is null || AutocadMcp.Host.Tools.Find(o.Tool) is not null)
        && (o.Script is null || File.Exists(Path.Combine(home.Root, o.Script)));

    static Task<JsonObject> Totals(Call call)
    {
        var home = call.Services.Home;
        var answer = Answer("registry_coverage", "ok");
        answer["registry_schema"] = Format(home);
        foreach (var (key, value) in Coverage(home)) answer[key] = value?.DeepClone();
        return Task.FromResult(answer);
    }

    static Task<JsonObject> Explain(Call call)
    {
        var id = call.Text("op_id");
        var operations = call.Services.Home.Operations;
        var operation = operations.Find(id);
        var answer = Answer("registry_explain", operation is null ? "not_found" : "ok");
        answer["operation"] = id;
        if (operation is null)
        {
            answer["reason"] = $"operation '{id}' not found in registry; cad.registry_list names the operations";
            answer["known_count"] = operations.All.Count;
        }
        else
        {
            answer["registry_operation_status"] = operation.Status;
            answer["record"] = Described(operation);
        }
        return Task.FromResult(answer);
    }

    static JsonObject Described(Operation operation)
    {
        var record = (JsonObject)operation.Record.DeepClone();
        record.Remove("also");
        var also = operation.Modes.Skip(1).Where(m => m != "write_original").ToArray();
        if (also.Length > 0) record["also"] = new JsonArray([.. also.Select(m => JsonValue.Create(m))]);
        record["needs"] = operation.Needs;
        if (operation.Tool is { } tool) record["tool_args"] = AutocadMcp.Host.Tools.Find(tool)?.Schema();
        return record;
    }

    static Task<JsonObject> List(Call call)
    {
        var family = call.Has("family") ? call.Text("family") : null;
        var prefix = call.Has("prefix") ? call.Text("prefix") : null;
        var home = call.Services.Home;
        var known = home.Operations.All;
        var narrowed = family is not null || prefix is not null;
        var chosen = known
            .Where(o => (family is null || o.Family == family) && (prefix is null || o.Id.StartsWith(prefix, StringComparison.Ordinal)))
            .OrderBy(o => o.Id, StringComparer.Ordinal)
            .ToArray();
        var answer = Answer("registry_list", chosen.Length > 0 || !narrowed ? "ok" : "not_found");
        answer["registry_schema"] = Format(home);
        answer["operation_count"] = chosen.Length;
        answer["wired_count"] = chosen.Count(o => o.Status == "implemented");
        answer["known_count"] = known.Count;
        if ((string?)answer["status"] == "not_found")
        {
            answer["reason"] = "no operation matches";
            answer["families"] = new JsonArray([.. known.Select(o => o.Family).Distinct().Order(StringComparer.Ordinal).Select(f => JsonValue.Create(f))]);
        }
        answer["operations"] = new JsonArray([.. chosen.Select(o => Row(o, narrowed))]);
        return Task.FromResult(answer);
    }

    static JsonObject Row(Operation operation, bool summarized)
    {
        var row = new JsonObject { ["id"] = operation.Id, ["family"] = operation.Family, ["status"] = operation.Status, ["write_mode"] = operation.Mode };
        if (operation.Needs != "database") row["needs"] = operation.Needs;
        if (operation.Tool is { } tool) row["tool"] = tool;
        if (operation.Script is { } script) row["script"] = script;
        if (summarized) row["summary"] = operation.Summary;
        return row;
    }

    static JsonObject Answer(string name, string status) => new() { ["schema"] = Names.Of($"cadctl.{name}.v1"), ["status"] = status };

    static JsonObject Tally(IEnumerable<string> keys) =>
        new(keys.CountBy(k => k).OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => KeyValuePair.Create(p.Key, (JsonNode?)p.Value)));

    static string? Format(Home home)
    {
        using var file = Json.Open(Path.Combine(home.Config, "operations.json"));
        return file.RootElement.GetProperty("schema").GetString();
    }
}
