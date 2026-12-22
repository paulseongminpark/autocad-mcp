using System.Text.Json;

namespace AutocadMcp.Ir;

public readonly record struct Probe(string Section, string? Key = null)
{
    public static Probe Handle(string handle) => new("handles", Bare(handle));

    public static string Bare(string handle) => handle.Trim().ToUpperInvariant().TrimStart('0');
}

public sealed record Fact(long Count, string? Missing = null);

public sealed class PatchFacts
{
    readonly Dictionary<Probe, Fact> facts;

    PatchFacts(Dictionary<Probe, Fact> facts, long entities) => (this.facts, Entities) = (facts, entities);

    public long Entities { get; }
    public IReadOnlyDictionary<Probe, Fact> Facts => facts;

    public static PatchFacts Read(string path, IEnumerable<PatchCondition> conditions)
    {
        using var ir = Json.Open(path);
        return Read(ir.RootElement, conditions);
    }

    public static PatchFacts Read(JsonElement ir, IEnumerable<PatchCondition> conditions)
    {
        var facts = new Dictionary<Probe, Fact>();
        foreach (var section in conditions.Select(c => c.Probe).Distinct().GroupBy(p => p.Section))
        {
            var home = section.Key == "handles" ? "entities" : section.Key;
            if (Section(ir, home) is not { } records)
            {
                foreach (var probe in section) facts[probe] = new(0, $"the drawing IR has no {home[(home.IndexOf('.') + 1)..]} section");
                continue;
            }
            var counts = section.Where(p => p.Key is not null).ToDictionary(p => p.Key!, _ => 0L);
            if (counts.Count > 0)
                foreach (var key in Keys(ir, section.Key, records))
                    if (key is not null && counts.TryGetValue(key, out var count)) counts[key] = count + 1;
            foreach (var probe in section) facts[probe] = new(probe.Key is null ? records.GetArrayLength() : counts[probe.Key]);
        }
        return new(facts, Entity(ir));
    }

    static IEnumerable<string?> Keys(JsonElement ir, string section, JsonElement records) => section switch
    {
        "entities" => Texts(records, "dxf_name").Select(t => t?.ToUpperInvariant()),
        "handles" => Holders(ir, records).SelectMany(h => Texts(h, "handle")).Select(h => h is null ? null : Probe.Bare(h)),
        _ => Texts(records, "name").Select(t => t?.ToUpperInvariant())
    };

    static IEnumerable<JsonElement> Holders(JsonElement ir, JsonElement entities)
    {
        yield return entities;
        foreach (var name in (string[])["block_definitions", "block_references", "layouts", "xrecords", "xrefs"])
            if (Section(ir, name) is { } records) yield return records;
        if (ir.TryGetProperty("symbol_tables", out var tables) && tables.ValueKind is JsonValueKind.Object)
            foreach (var table in tables.EnumerateObject().Where(t => t.Value.ValueKind is JsonValueKind.Array)) yield return table.Value;
        if (Section(ir, "block_definitions") is not { } definitions) yield break;
        foreach (var definition in definitions.EnumerateArray().Where(d => d.ValueKind is JsonValueKind.Object))
            foreach (var name in (string[])["entities", "def_entities"])
                if (Section(definition, name) is { } inside) yield return inside;
    }

    static IEnumerable<string?> Texts(JsonElement records, string field) =>
        records.EnumerateArray().Select(r => r.ValueKind is JsonValueKind.Object && r.TryGetProperty(field, out var value) && value.ValueKind is JsonValueKind.String ? value.GetString() : null);

    static JsonElement? Section(JsonElement owner, string path)
    {
        foreach (var name in path.Split('.'))
            if (owner.ValueKind is not JsonValueKind.Object || !owner.TryGetProperty(name, out owner)) return null;
        return owner.ValueKind is JsonValueKind.Array ? owner : null;
    }

    static long Entity(JsonElement ir) =>
        ir.TryGetProperty("diagnostics", out var d) && d.ValueKind is JsonValueKind.Object && d.TryGetProperty("entity_count", out var n) && n.TryGetInt64(out var count) ? count
        : Section(ir, "entities")?.GetArrayLength() ?? 0;
}
