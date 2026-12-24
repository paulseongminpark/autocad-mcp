using System.Text.Json;
using System.Text.Json.Nodes;

namespace AutocadMcp.Ir;

public static partial class Diff
{
    static JsonArray Blocks(JsonElement before, JsonElement after)
    {
        var tolerance = new DiffTolerance(LengthTolerance);
        var rows = new JsonArray();
        foreach (var (name, was, item) in Paired(Definitions(before), Definitions(after)))
        {
            var (old, now) = (Members(was), Members(item));
            var join = DiffGeometry.Join(old, now, tolerance);
            if (was is not null && item is not null && join.Removed.Count + join.Added.Count + join.Modified.Count == 0) continue;
            rows.Add((JsonNode)new JsonObject
            {
                ["name"] = name,
                ["a_total"] = old.Count,
                ["b_total"] = now.Count,
                ["diff0"] = join.Unchanged,
                ["removed"] = join.Removed.Count,
                ["added"] = join.Added.Count,
                ["modified"] = join.Modified.Count,
                ["missing_side"] = was is null ? "a" : item is null ? "b" : null
            });
        }
        return rows;
    }

    static IEnumerable<(string Name, JsonElement? Was, JsonElement? Is)> Paired(SortedDictionary<string, JsonElement> olds, SortedDictionary<string, JsonElement> nows)
    {
        var called = new Dictionary<string, string>();
        foreach (var (name, definition) in olds) if (definition.Get("handle").Str() is { } handle) called[handle] = name;
        var renumbered = new Dictionary<string, string>();
        foreach (var (name, definition) in nows)
            if (definition.Get("handle").Str() is { } handle && called.TryGetValue(handle, out var was) && was != name && DiffNames.AreRenumbered(was, name)) renumbered[was] = name;
        var taken = renumbered.Values.ToHashSet();
        foreach (var (name, was) in olds)
        {
            var now = renumbered.GetValueOrDefault(name) ?? (taken.Contains(name) ? null : name);
            yield return now is not null && nows.Remove(now, out var item) ? (now, was, item) : (name, was, null);
        }
        foreach (var (name, item) in nows) yield return (name, null, item);
    }

    static SortedDictionary<string, JsonElement> Definitions(JsonElement ir)
    {
        var named = new SortedDictionary<string, JsonElement>(StringComparer.Ordinal);
        var list = ir.Get("block_definitions");
        if (list.ValueKind is JsonValueKind.Array)
            foreach (var definition in list.EnumerateArray())
                if (definition.Get("name").Str() is { } name && !DiffNames.IsOfDimension(name)) named[name] = definition;
        return named;
    }

    static List<DiffEntity> Members(JsonElement? of)
    {
        if (of is not { } definition) return [];
        var list = definition.Get("def_entities");
        if (list.Absent()) list = definition.Get("entities");
        return list.ValueKind is JsonValueKind.Array ? [.. list.EnumerateArray().Where(e => e.ValueKind is JsonValueKind.Object).Select(e => DiffNotation.Canonical(e, DiffEntity.Read(e)))] : [];
    }
}
