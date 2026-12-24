using System.Text.Json.Nodes;

namespace AutocadMcp.Host;

public sealed class RouterTools(Home home, string python)
{
    public RouterPython Python { get; } = new(home, python);

    public async Task<(bool Available, JsonArray Required)> Of(string route, CancellationToken stop) => route switch
    {
        RouterRoutes.Drawing => Program("accoreconsole", Autocad()?.Console),
        RouterRoutes.Libredwg => Program("dwgread", Libredwg.Program),
        _ => await Python.Tools(route, stop)
    };

    public async Task<JsonObject> Status(RouterRoutes routes, CancellationToken stop)
    {
        var told = new JsonArray();
        var missing = new JsonArray();
        foreach (var record in routes.Records)
        {
            var id = RouterRoutes.Id(record);
            var (available, required) = await Of(id, stop);
            if (!available) missing.Add((JsonNode)id);
            told.Add((JsonNode)new JsonObject
            {
                ["route"] = id,
                ["priority"] = record["priority"]?.DeepClone(),
                ["engine"] = record["engine"]?.DeepClone(),
                ["available"] = available,
                ["can_do"] = record["can_do"]?.DeepClone(),
                ["entrypoint"] = record["entrypoint"]?.DeepClone(),
                ["tools"] = record["tools"]?.DeepClone(),
                ["required"] = required,
                ["intents"] = record["intents"]?.DeepClone(),
                ["fallback_to"] = record["fallback_to"]?.DeepClone()
            });
        }
        return Router.Told("autocad_router_status.v2", missing.Count == 0 ? "ALL_AVAILABLE" : "PARTIAL",
            ("router_home", home.Root), ("python_exe", Python.Program), ("route_count", told.Count), ("available_count", told.Count - missing.Count),
            ("unavailable", missing), ("native_modules", Modules()), ("routes", told));
    }

    JsonObject Modules()
    {
        var files = Autocad() is { } autocad ? Directory.GetFiles(autocad.Engine.Unpack(home.Local)) : [];
        return new()
        {
            ["status"] = files.Length > 0 ? "PRESENT" : "MISSING",
            ["modules"] = new JsonArray([.. files.Select(f => new JsonObject { ["path"] = f, ["exists"] = true, ["bytes"] = new FileInfo(f).Length })])
        };
    }

    Autocad? Autocad()
    {
        try { return home.Autocad; }
        catch (EngineFailure) { return null; }
    }

    static (bool, JsonArray) Program(string name, string? path) => (path is not null, new JsonArray(new JsonObject { ["name"] = name, ["path"] = path, ["present"] = path is not null, ["kind"] = "cli" }));
}
