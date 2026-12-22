using System.Text.Json;
using System.Text.Json.Nodes;

namespace AutocadMcp.Ir;

public static partial class Diff
{
    public static JsonObject Blocks(JsonElement before, JsonElement after, double tolerance = LengthTolerance)
    {
        var (olds, oldCaches) = Definitions(before);
        var (nows, nowCaches) = Definitions(after);
        var requested = new DiffTolerance(tolerance);
        var rows = new JsonArray();
        var oldKinds = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var nowKinds = new SortedDictionary<string, int>(StringComparer.Ordinal);
        int oldTotal = 0, nowTotal = 0, sameTotal = 0, oldFitted = 0, nowFitted = 0;

        foreach (var name in olds.Keys.Concat(nows.Keys.Where(n => !olds.ContainsKey(n)).Order(StringComparer.Ordinal)).ToArray())
        {
            var had = olds.TryGetValue(name, out var oldDefinition);
            var has = nows.TryGetValue(name, out var nowDefinition);
            var old = Members(oldDefinition, oldKinds, ref oldFitted);
            var now = Members(nowDefinition, nowKinds, ref nowFitted);
            var join = DiffGeometry.Join(old, now, requested);
            oldTotal += old.Count;
            nowTotal += now.Count;
            sameTotal += join.Unchanged;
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

        return new JsonObject
        {
            ["schema"] = Names.Of("blockdef_diff.v1"),
            ["per_def"] = rows,
            ["totals"] = new JsonObject
            {
                ["a_def_count"] = olds.Count,
                ["b_def_count"] = nows.Count,
                ["a_entity_total"] = oldTotal,
                ["b_entity_total"] = nowTotal,
                ["diff0_total"] = sameTotal,
                ["interior_diff0_fraction"] = oldTotal > 0 ? (double)sameTotal / oldTotal : null,
                ["spline_fit_authored_a"] = oldFitted,
                ["spline_fit_authored_b"] = nowFitted,
                ["derived_cache_excluded"] = new JsonObject
                {
                    ["name_pattern"] = @"^\*D\d+$",
                    ["a_def_count"] = oldCaches.Count,
                    ["b_def_count"] = nowCaches.Count,
                    ["a_entity_total"] = oldCaches.Sum(Size),
                    ["b_entity_total"] = nowCaches.Sum(Size)
                }
            },
            ["by_kind_gap"] = new JsonObject(oldKinds.Keys.Union(nowKinds.Keys).Order(StringComparer.Ordinal).Select(kind => KeyValuePair.Create(kind,
                (JsonNode?)new JsonObject { ["a_count"] = oldKinds.GetValueOrDefault(kind), ["b_count"] = nowKinds.GetValueOrDefault(kind) })))
        };
    }

    static (SortedDictionary<string, JsonElement> Named, List<JsonElement> Caches) Definitions(JsonElement ir)
    {
        var named = new SortedDictionary<string, JsonElement>(StringComparer.Ordinal);
        var list = ir.Get("block_definitions");
        if (list.ValueKind is JsonValueKind.Array)
            foreach (var definition in list.EnumerateArray())
                if (definition.Get("name").Str() is { } name) named[name] = definition;
        var caches = named.Where(d => IsDimensionCache(d.Key)).ToList();
        foreach (var cache in caches) named.Remove(cache.Key);
        return (named, [.. caches.Select(c => c.Value)]);
    }

    static bool IsDimensionCache(string name) => name is ['*', 'D', _, ..] && name.Skip(2).All(char.IsDigit);

    static IEnumerable<JsonElement> Records(JsonElement definition)
    {
        var list = definition.Get("def_entities");
        if (list.Absent()) list = definition.Get("entities");
        return list.ValueKind is JsonValueKind.Array ? list.EnumerateArray().Where(e => e.ValueKind is JsonValueKind.Object) : [];
    }

    static int Size(JsonElement definition) => Records(definition).Count();

    static List<DiffEntity> Members(JsonElement definition, SortedDictionary<string, int> kinds, ref int fitted)
    {
        var members = new List<DiffEntity>();
        foreach (var record in Records(definition))
        {
            var geometry = record.Get("geometry");
            var kind = geometry.Get("kind").Str() ?? "";
            kinds[kind] = kinds.GetValueOrDefault(kind) + 1;
            if (kind == "spline" && geometry.Get("fit_points").Truthy()) fitted++;
            members.Add(DiffNotation.Canonical(record, DiffEntity.Read(record)));
        }
        return members;
    }
}
