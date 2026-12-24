using System.Text.Json.Nodes;
using AutocadMcp.Ir;

namespace AutocadMcp.Host;

public static class RegistrySync
{
    public static readonly Tool[] Tools =
    [
        new("cad.registry_sync", "Rewrite config/operations.json from what the engine declares about its operations.",
            [new("check", Kind.Flag, "Only say what differs.", Default: "false")], Sync, Listed: false)
    ];

    static async Task<JsonObject> Sync(Call call)
    {
        var file = call.Services.Home.Registry;
        var registry = Json.ReadObject(file);
        var known = registry["operations"]!.AsArray().Select(o => o!.AsObject()).ToDictionary(Id);
        var said = await call.Services.Engine.Run(new Order(null, [new Step("inspect.engine.operations")]), call.Stop);
        var declared = (said.Body["steps"]?[0]?["result"]?["operations"] ?? throw new EngineFailure("ENGINE_DID_NOT_DESCRIBE", said.Body.ToJsonString())).AsArray().Select(o => o!.AsObject()).ToDictionary(Id);

        var rows = known.Keys.Union(declared.Keys).Order(StringComparer.Ordinal)
            .Select(id => declared.TryGetValue(id, out var made) ? Row(made, known.GetValueOrDefault(id), known.Values) : known[id]).ToArray();
        var added = declared.Keys.Except(known.Keys).ToArray();
        var changed = rows.Where(r => known.TryGetValue(Id(r), out var old) && !JsonNode.DeepEquals(r, old)).Select(Id).ToArray();
        var missing = known.Values.Where(o => (string?)o["status"] == "implemented" && o["tool"] is null && o["script"] is null && !declared.ContainsKey(Id(o))).Select(Id).ToArray();
        var differs = added.Length + changed.Length > 0;
        var check = call.Flag("check");
        if (differs && !check)
            File.WriteAllText(file, $$"""{"schema": {{registry["schema"]!.ToJsonString()}}, "operations": [{{"\n"}}{{string.Join(",\n", rows.Select(r => r.ToJsonString(Json.Tight)))}}{{"\n"}}]}{{"\n"}}""");

        var reason = missing.Length > 0 ? "the engine lacks operations that the registry calls implemented" : differs && check ? "the registry differs from the engine; run: autocad-mcp registry sync" : null;
        var answer = new JsonObject { ["schema"] = Names.Of("cadctl.registry_sync.v1"), ["status"] = reason is null ? "ok" : "error" };
        if (reason is not null) answer["reason"] = reason;
        answer["file"] = file;
        answer["operation_count"] = rows.Length;
        answer["added"] = Listed(added);
        answer["changed"] = Listed(changed);
        answer["missing"] = Listed(missing);
        return answer;
    }

    static JsonObject Row(JsonObject made, JsonObject? known, IEnumerable<JsonObject> others)
    {
        var writes = (bool)made["writes"]!;
        var row = new JsonObject
        {
            ["id"] = Id(made),
            ["family"] = (string)(known ?? others.MaxBy(o => Shared(Id(o), Id(made)))!)["family"]!,
            ["status"] = "implemented",
            ["summary"] = (string)made["summary"]! is { Length: > 0 } summary ? summary : (string?)known?["summary"] ?? ""
        };
        if (known?["tool"] is { } tool) row["tool"] = tool.DeepClone();
        row["write_mode"] = writes ? (string?)known?["write_mode"] is { } mode and not "read" ? mode : "write_copy" : "read";
        if (known?["also"] is { } also) row["also"] = also.DeepClone();
        if ((string)made["needs"]! is not "database" and var needs) row["needs"] = needs;
        row["args"] = made["args"]!.DeepClone();
        return row;
    }

    static int Shared(string a, string b) => a.Zip(b).TakeWhile(p => p.First == p.Second).Count();

    static string Id(JsonObject operation) => (string)operation["id"]!;

    static JsonArray Listed(string[] ids) => new([.. ids.Select(i => JsonValue.Create(i))]);
}
