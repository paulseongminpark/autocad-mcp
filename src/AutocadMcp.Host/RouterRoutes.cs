using System.Text.Json.Nodes;
using AutocadMcp.Ir;

namespace AutocadMcp.Host;

public sealed class RouterRoutes(JsonObject config)
{
    public const string Drawing = "dwg_truth_autocad";
    public const string Libredwg = "dwg_libredwg_sidecar";

    readonly JsonObject[] records = [.. config["routes"]!.AsArray().Select(r => r!.AsObject())];

    public IReadOnlyList<JsonObject> Records => records;

    public static RouterRoutes Load(string path) => new(Json.ReadObject(path));

    public static string Id(JsonObject record) => (string)record["id"]!;

    public async Task<JsonObject> Select(string intent, string route, Func<string, Task<bool>> available)
    {
        if (route.Length > 0)
        {
            var asked = Find(route) ?? throw new RouterRefusal($"Unknown route: {route}");
            return new()
            {
                ["intent"] = intent,
                ["requested_route"] = route,
                ["selected_route"] = Id(asked),
                ["forced"] = true,
                ["available"] = await available(Id(asked)),
                ["reason"] = "Route explicitly requested via -Route.",
                ["fallback_chain"] = asked["fallback_to"]!.DeepClone()
            };
        }

        var mapped = Meant(intent) ?? throw new RouterRefusal($"Intent '{intent}' does not map to any route. Known intents: {string.Join(", ", config["intent_aliases"]!.AsObject().Select(a => a.Key))}");
        var id = Id(mapped);
        var ready = await available(id);
        var tried = new List<string> { id };
        string? instead = null;
        if (!ready)
            foreach (var next in mapped["fallback_to"]!.AsArray().Select(f => (string)f!))
            {
                tried.Add(next);
                if (!await available(next)) continue;
                instead = next;
                break;
            }
        return new()
        {
            ["intent"] = intent,
            ["mapped_route"] = id,
            ["mapped_available"] = ready,
            ["selected_route"] = instead ?? id,
            ["fell_back"] = instead is not null,
            ["available"] = ready || instead is not null,
            ["reason"] = ready ? $"Mapped route '{id}' available."
                : instead is not null ? $"Mapped route '{id}' unavailable; fell back to '{instead}'."
                : $"Mapped route '{id}' unavailable and no available fallback.",
            ["fallback_chain"] = mapped["fallback_to"]!.DeepClone(),
            ["chain_tried"] = new JsonArray([.. tried.Select(t => JsonValue.Create(t))])
        };
    }

    JsonObject? Meant(string intent) =>
        (config["intent_aliases"]!.AsObject().FirstOrDefault(a => a.Key.Equals(intent, StringComparison.OrdinalIgnoreCase)).Value is { } alias ? Find((string)alias!) : null)
        ?? Find(intent)
        ?? records.FirstOrDefault(r => r["intents"]!.AsArray().Any(i => intent.Equals((string)i!, StringComparison.OrdinalIgnoreCase)));

    JsonObject? Find(string id) => records.FirstOrDefault(r => Id(r).Equals(id, StringComparison.OrdinalIgnoreCase));
}
