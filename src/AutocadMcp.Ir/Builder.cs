using System.Collections.Concurrent;
using System.Text;
using System.Text.Json.Nodes;

namespace AutocadMcp.Ir;

public sealed record Origin(string Path, long Bytes, string Sha256, string ReadAt, JsonObject Producer)
{
    public string Original { get; init; } = Path;
    public string? Phase { get; init; }
}

public sealed record Built(int Entities, string CoverageLevel, string[] SectionsPresent, string[] Incomplete, string[] Warnings);

public static class Builder
{
    public const string Extractor = "native_objectarx";
    public const string Level = "native_full";
    const string Tier = "native_arx";
    const string Route = "dwg_truth_autocad";
    const string Profile = "dwg_graph_ir.e212_native_scene_v2";
    const int ChunkSize = 256;

    static readonly int[] ProfiledUnits = [1, 2, 4, 5, 6];

    public static Built Build(GraphAnswer answer, Origin origin, Stream to)
    {
        var layouts = new Layouts(answer.Section("layouts"));
        var populations = Lift(answer, layouts);
        var drawn = populations[0];
        var head = new Sink();

        head.Add("{"u8).Member("schema"u8, Json(Names.Of("dwg_graph_ir.v1"))).Member("ir_version"u8, "\"1.1.0\""u8).Member("coverage_level"u8, Json(Level))
            .Member("source"u8, Json(Source(origin))).Member("database"u8, answer.Section("database")).Name("symbol_tables"u8);
        Tables(answer.Section("symbol_tables"), answer.Section("block_table_records"), head);
        head.Name("block_definitions"u8).Add("["u8);
        foreach (var (definition, members) in answer.Definitions.Zip(populations.Skip(1)))
        {
            head.Item("{"u8);
            foreach (var (name, value) in definition.Members)
                if (name == "def_entities") Entities(members, head.Name("def_entities"u8), to);
                else head.Member(Encoding.UTF8.GetBytes(name), answer.At(value));
            head.Add("}"u8);
        }
        head.Add("]"u8).Name("block_references"u8).Add("["u8);
        foreach (var chunk in populations.SelectMany(p => p))
            if (chunk.References.Length > 0) head.Item(chunk.References.Written);
        head.Add("]"u8);
        foreach (var name in (string[])["xrefs", "dictionaries", "extension_dictionaries", "xrecords", "layouts"]) head.Member(Encoding.UTF8.GetBytes(name), answer.Section(name));
        Entities(drawn, head.Name("entities"u8), to);

        var (diagnostics, built) = Diagnose(drawn, [.. populations.SelectMany(p => p).SelectMany(c => c.Unreadable)], answer);
        head.Member("diagnostics"u8, Json(diagnostics));
        if (answer.Section("producer_profile") is { IsEmpty: false } profile)
        {
            if (Names.Is(profile.Text(), Profile) && ProfiledUnits.Contains((int)answer.Section("database").Member("units"u8).Member("insunits"u8).Number()))
                head.Member("producer_profile"u8, Json(Names.Of(Profile))).Member("producer_profile_version"u8, answer.Section("profile_version"));
            head.Member("numeric_contract"u8, answer.Section("numeric_contract"));
        }
        head.Add("}\n"u8).Pour(to);
        return built;
    }

    static Chunk[][] Lift(GraphAnswer answer, Layouts layouts)
    {
        var populations = answer.Definitions.Select(d => d.Entities).Prepend(answer.Entities).Select(p => p.Chunk(ChunkSize).ToArray()).ToArray();
        var lifted = populations.Select(p => new Chunk[p.Length]).ToArray();
        var work = populations.SelectMany((p, i) => p.Select((entities, n) => (i, n, entities))).ToArray();
        Parallel.ForEach(Partitioner.Create(work, true), job =>
        {
            var chunk = lifted[job.i][job.n] = new(layouts, Decoded, Undecoded);
            foreach (var entity in job.entities) chunk.Add(answer.At(entity));
        });
        return lifted;
    }

    static readonly byte[] Decoded = Maker(true), Undecoded = Maker(false);

    static byte[] Maker(bool decoded) => Json(new JsonObject { ["extractor"] = Extractor, ["engine_tier"] = Tier, ["route"] = Route, ["decoded"] = decoded });

    static void Entities(Chunk[] chunks, Sink head, Stream to)
    {
        var ordinals = Ordinals([.. chunks.SelectMany(c => c.Rows)]);
        var n = 0;
        head.Add("["u8);
        foreach (var chunk in chunks)
        {
            var from = 0;
            foreach (var row in chunk.Rows)
            {
                head.Item(chunk.Text.Written[from..row.End]).Name("stable_id"u8);
                row.Identity.Write(head);
                head.Name("stable_id_ordinal"u8).Add($"{ordinals[n++]}}}");
                from = row.End;
            }
            head.Pour(to);
        }
        head.Add("]"u8);
    }

    static int[] Ordinals(Row[] rows)
    {
        var order = Enumerable.Range(0, rows.Length).ToArray();
        Array.Sort(order, (a, b) => rows[a].Identity.CompareTo(rows[b].Identity) is not 0 and var byIdentity ? byIdentity
            : rows[a].Handle.AsSpan().SequenceCompareTo(rows[b].Handle) is not 0 and var byHandle ? byHandle : a - b);
        var ordinals = new int[rows.Length];
        for (var i = 1; i < order.Length; i++)
            if (rows[order[i]].Identity == rows[order[i - 1]].Identity) ordinals[order[i]] = ordinals[order[i - 1]] + 1;
        return ordinals;
    }

    static void Tables(ReadOnlySpan<byte> tables, ReadOnlySpan<byte> blocks, Sink to)
    {
        to.Add("{"u8);
        for (var parts = new Parts(tables); parts.Next();)
        {
            to.Name(parts.Name);
            if (parts.Name.SequenceEqual("viewports"u8)) Views(parts.Value, to); else to.Add(parts.Value);
        }
        to.Member("block_table_records"u8, blocks).Add("}"u8);
    }

    static void Views(ReadOnlySpan<byte> views, Sink to)
    {
        to.Add("["u8);
        for (var each = new Parts(views); each.Next();)
        {
            to.Item("{"u8);
            for (var parts = new Parts(each.Value); parts.Next();)
            {
                to.Name(parts.Name);
                if (parts.Value[0] != '{') { to.Add(parts.Value); continue; }
                to.Add("["u8);
                for (var axes = new Parts(parts.Value); axes.Next();) to.Item(default).Floats(axes.Value);
                to.Add("]"u8);
            }
            to.Add("}"u8);
        }
        to.Add("]"u8);
    }

    static JsonObject Source(Origin origin)
    {
        var source = new JsonObject
        {
            ["dwg_path"] = origin.Path,
            ["original_path"] = origin.Original,
            ["dwg_name"] = Path.GetFileName(origin.Original),
            ["format"] = "dwg",
            ["byte_size"] = origin.Bytes,
            ["sha256"] = origin.Sha256,
            ["extracted_at"] = origin.ReadAt,
            ["producer"] = origin.Producer.DeepClone(),
            ["extractor"] = Extractor,
            ["engine_tier"] = Tier
        };
        if (origin.Phase is { } phase) source["phase"] = phase;
        return source;
    }

    static (JsonObject, Built) Diagnose(Chunk[] drawn, string[] unreadable, GraphAnswer answer)
    {
        var count = drawn.Sum(c => c.Rows.Count);
        var types = new JsonObject();
        foreach (var (type, n) in drawn.SelectMany(c => c.Types)) types[type] = (int?)types[type] + n ?? n;
        var native = JsonNode.Parse(answer.Section("coverage"))!.AsObject();
        int model = Whole("modelspace_entities"), paper = Whole("paperspace_entities");
        string[] incomplete = [.. native["incomplete_entities"]!.AsArray().Select(h => (string)h!), .. unreadable];
        string[] present = ["entities", .. native["sections_present"]!.AsArray().Select(s => (string)s!)];
        string[] warnings =
        [
            .. model + paper == count ? (string[])[] : [$"native modelspace+paperspace entities {model + paper} != realized {count}"],
            .. unreadable.Length == 0 ? (string[])[] : [$"entities with a coordinate that is not a number: {string.Join(", ", unreadable)}"]
        ];
        var diagnostics = new JsonObject
        {
            ["entity_count"] = count,
            ["count_scope"] = drawn.Any(c => c.OnPaper) ? "modelspace_and_paperspace" : "modelspace",
            ["realized_entity_count"] = count,
            ["entities_by_type"] = types,
            ["warnings"] = Strings(warnings),
            ["errors"] = new JsonArray(),
            ["coverage"] = new JsonObject
            {
                ["modelspace_count_from_native"] = model,
                ["paperspace_count_from_native"] = paper,
                ["realized_entity_count"] = count,
                ["match"] = model + paper == count,
                ["sections_present"] = Strings(present),
                ["sections_skipped"] = native["sections_skipped"]!.DeepClone(),
                ["section_status"] = new JsonObject(native.Where(s => s.Value is JsonValue).Select(s => KeyValuePair.Create(s.Key, s.Value?.DeepClone()))),
                ["counts"] = native["counts"]!.DeepClone(),
                ["proxy_or_undecoded_count"] = drawn.Sum(c => c.Undecoded),
                ["incomplete_entities"] = Strings(incomplete)
            },
            ["engines"] = new JsonArray(new JsonObject { ["extractor"] = Extractor, ["engine_tier"] = Tier, ["entity_count"] = count })
        };
        return (diagnostics, new(count, Level, present, incomplete, warnings));

        int Whole(string name) => (int)answer.Section(name).Number();
    }

    static JsonArray Strings(IEnumerable<string> values) => [.. values.Select(v => (JsonNode)v)];

    static byte[] Json(JsonNode value) => Encoding.UTF8.GetBytes(value.ToJsonString(Ir.Json.Tight));
}
