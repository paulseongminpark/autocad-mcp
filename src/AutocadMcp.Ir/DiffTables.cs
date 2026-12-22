using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AutocadMcp.Ir;

public static partial class Diff
{
    static readonly string[] Lists = ["layouts", "xrefs", "dictionaries", "extension_dictionaries", "xrecords"];
    static readonly HashSet<string> Counted = ["entity_count", "sortents"];

    static JsonArray Tables(JsonElement before, JsonElement after)
    {
        var rows = new JsonArray();
        var (old, now) = (before.Get("symbol_tables"), after.Get("symbol_tables"));
        if (old.ValueKind is JsonValueKind.Object)
            foreach (var table in old.EnumerateObject()) Table(rows, table.Name, table.Value, now.Get(table.Name));
        foreach (var list in Lists) Table(rows, list, before.Get(list), after.Get(list));
        return rows;
    }

    static void Table(JsonArray rows, string table, JsonElement before, JsonElement after)
    {
        if (before.ValueKind is not JsonValueKind.Array || after.ValueKind is not JsonValueKind.Array) return;
        var (old, now) = (ByKey(before), ByKey(after));
        foreach (var (key, record) in now) if (!old.ContainsKey(key)) rows.Add((JsonNode)Row(record, "added"));
        foreach (var (key, record) in old)
            if (!now.TryGetValue(key, out var later)) rows.Add((JsonNode)Row(record, "removed"));
            else if (Differing(record, later) is { Count: > 0 } fields)
            {
                var row = Row(later, "modified");
                row["fields"] = fields;
                rows.Add((JsonNode)row);
            }

        JsonObject Row(JsonElement record, string change)
        {
            var row = new JsonObject { ["table"] = table, ["change"] = change };
            foreach (var key in (string[])["handle", "name", "key", "owner_handle"]) if (record.Get(key).Str() is { } value) row[key] = value;
            return row;
        }
    }

    static Dictionary<string, JsonElement> ByKey(JsonElement list)
    {
        var found = new Dictionary<string, JsonElement>();
        foreach (var record in list.EnumerateArray()) found[record.Get("handle").Str() ?? record.Get("name").Str() ?? $"#{found.Count}"] = record;
        return found;
    }

    static JsonArray Differing(JsonElement before, JsonElement after)
    {
        var fields = new JsonArray();
        foreach (var name in before.EnumerateObject().Concat(after.EnumerateObject()).Select(p => p.Name).Distinct().Where(n => !Counted.Contains(n)))
        {
            var (old, now) = (before.Get(name), after.Get(name));
            if (DiffValues.Near(old, now) || name is "name" && AnonymousKind(old) is { } kind && kind == AnonymousKind(now)) continue;
            var field = new JsonObject { ["field"] = name };
            if (Short(old) && Short(now)) (field["before"], field["after"]) = (Node(old), Node(now));
            fields.Add((JsonNode)field);
        }
        return fields;

        static string? AnonymousKind(JsonElement name) => name.Str() is { } text && Anonymous().Match(text) is { Success: true } found ? found.Groups["kind"].Value : null;

        static bool Short(JsonElement value) => value.ValueKind is not JsonValueKind.Object && (value.ValueKind is not JsonValueKind.Array || value.GetArrayLength() <= 4);
    }

    [GeneratedRegex(@"^\*(?<kind>[A-Z])\d+$")]
    private static partial Regex Anonymous();
}
