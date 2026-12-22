using System.Text.Json;
using System.Text.Json.Nodes;

namespace AutocadMcp.Ir;

public static partial class Diff
{
    static JsonArray Blocks(JsonElement before, JsonElement after)
    {
        var (olds, nows) = (Definitions(before), Definitions(after));
        var tolerance = new DiffTolerance(LengthTolerance);
        var rows = new JsonArray();
        foreach (var name in olds.Keys.Concat(nows.Keys.Where(n => !olds.ContainsKey(n)).Order(StringComparer.Ordinal)))
        {
            var (had, has) = (olds.TryGetValue(name, out var was), nows.TryGetValue(name, out var item));
            var (old, now) = (Members(was), Members(item));
            var join = DiffGeometry.Join(old, now, tolerance);
            if (had && has && join.Removed.Count + join.Added.Count + join.Modified.Count == 0) continue;
            rows.Add((JsonNode)new JsonObject
            {
                ["name"] = name,
                ["a_total"] = old.Count,
                ["b_total"] = now.Count,
                ["diff0"] = join.Unchanged,
                ["removed"] = join.Removed.Count,
                ["added"] = join.Added.Count,
                ["modified"] = join.Modified.Count,
                ["missing_side"] = !had ? "a" : !has ? "b" : null
            });
        }
        return rows;
    }

    static SortedDictionary<string, JsonElement> Definitions(JsonElement ir)
    {
        var named = new SortedDictionary<string, JsonElement>(StringComparer.Ordinal);
        var list = ir.Get("block_definitions");
        if (list.ValueKind is JsonValueKind.Array)
            foreach (var definition in list.EnumerateArray())
                if (definition.Get("name").Str() is { } name && !IsDimensionCache(name)) named[name] = definition;
        return named;
    }

    static bool IsDimensionCache(string name) => name is ['*', 'D', _, ..] && name.Skip(2).All(char.IsDigit);

    static List<DiffEntity> Members(JsonElement definition)
    {
        var list = definition.Get("def_entities");
        if (list.Absent()) list = definition.Get("entities");
        return list.ValueKind is JsonValueKind.Array ? [.. list.EnumerateArray().Where(e => e.ValueKind is JsonValueKind.Object).Select(e => DiffNotation.Canonical(e, DiffEntity.Read(e)))] : [];
    }
}
