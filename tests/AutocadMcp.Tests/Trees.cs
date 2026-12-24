using System.Text.Json;
using System.Text.Json.Nodes;

namespace AutocadMcp.Tests;

static class Trees
{
    public static string? Difference(JsonNode? expected, JsonNode? actual, string at = "$") => (expected, actual) switch
    {
        (JsonObject was, JsonObject now) => was.Select(p => p.Key).Union(now.Select(p => p.Key)).Select(key => Difference(was[key], now[key], $"{at}.{key}")).FirstOrDefault(found => found is not null),
        (JsonArray was, JsonArray now) when was.Count == now.Count => was.Zip(now).Select((pair, i) => Difference(pair.First, pair.Second, $"{at}[{i}]")).FirstOrDefault(found => found is not null),
        _ => JsonNode.DeepEquals(expected, actual) || Near(expected, actual) ? null : $"{at}: {Short(expected)} became {Short(actual)}"
    };

    static bool Near(JsonNode? was, JsonNode? now) =>
        was?.GetValueKind() is JsonValueKind.Number && now?.GetValueKind() is JsonValueKind.Number && Math.Abs((double)was - (double)now) <= 1e-12 * Math.Max(1, Math.Abs((double)was));

    static string Short(JsonNode? node) => (node?.ToJsonString() ?? "null") is { Length: > 120 } text ? text[..120] + "…" : node?.ToJsonString() ?? "null";
}
