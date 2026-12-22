using System.Text;
using System.Text.Json.Nodes;

namespace AutocadMcp.Ir;

public sealed record Origin(string Path, long Bytes, string Sha256, DateTimeOffset ReadAt, JsonObject Producer);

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

    public static Built Build(ReadOnlyMemory<byte> graph, Origin origin, Stream to)
    {
        var sections = Sections(graph.Span);
        ReadOnlyMemory<byte> Section(string name) => sections.TryGetValue(name, out var range) ? graph[range] : default;
        var layouts = new Layouts(Section("layouts").Span);
        var drawn = Lift(Section("entities"), layouts);
        var head = new Sink();
        List<Chunk> defined = [];

        head.Add("{"u8).Member("schema"u8, Json(Names.Of("dwg_graph_ir.v1"))).Member("ir_version"u8, "\"1.1.0\""u8).Member("coverage_level"u8, Json(Level))
            .Member("source"u8, Json(Source(origin))).Member("database"u8, Section("database").Span).Name("symbol_tables"u8);
        Tables(Section("symbol_tables").Span, Section("block_table_records").Span, head);
        head.Name("block_definitions"u8).Add("["u8);
        for (var each = new Parts(Section("block_definitions").Span); each.Next();)
        {
            head.Item("{"u8);
            var at = sections["block_definitions"].Start.Value + each.ValueAt;
            for (var parts = new Parts(each.Value); parts.Next();)
            {
                head.Name(parts.Name);
                if (!parts.Name.SequenceEqual("def_entities"u8)) { head.Add(parts.Value); continue; }
                var members = Lift(graph.Slice(at + parts.ValueAt, parts.Value.Length), layouts);
                Flush(head, to);
                Entities(members, to);
                head.Add("]"u8);
                defined.AddRange(members);
            }
            head.Add("}"u8);
        }
        head.Add("]"u8).Name("block_references"u8).Add("["u8);
        foreach (var chunk in drawn.Concat(defined))
            if (chunk.References.Length > 0) head.Item(chunk.References.Written);
        head.Add("]"u8);
        foreach (var name in (string[])["xrefs", "dictionaries", "extension_dictionaries", "xrecords", "layouts"]) head.Name(Encoding.UTF8.GetBytes(name)).Add(Section(name).Span);
        head.Name("entities"u8);
        Flush(head, to);
        Entities(drawn, to);
        head.Add("]"u8);

        var (diagnostics, built) = Diagnose(drawn, defined, Section);
        head.Member("diagnostics"u8, Json(diagnostics));
        if (Section("producer_profile") is { IsEmpty: false } profile)
        {
            if (Names.Is(profile.Span.Text(), Profile) && ProfiledUnits.Contains((int)Section("database").Span.Member("units"u8).Member("insunits"u8).Number()))
                head.Member("producer_profile"u8, Json(Names.Of(Profile))).Member("producer_profile_version"u8, Section("profile_version").Span);
            head.Member("numeric_contract"u8, Section("numeric_contract").Span);
        }
        head.Add("}\n"u8);
        Flush(head, to);
        return built;
    }

    static Dictionary<string, Range> Sections(ReadOnlySpan<byte> graph)
    {
        var found = new Dictionary<string, Range>();
        for (var parts = new Parts(graph); parts.Next();) found[Encoding.UTF8.GetString(parts.Name)] = parts.ValueAt..(parts.ValueAt + parts.Value.Length);
        return found;
    }

    static Chunk[] Lift(ReadOnlyMemory<byte> entities, Layouts layouts)
    {
        var bounds = new List<Range>();
        for (var each = new Parts(entities.Span); each.Next();) bounds.Add(each.ValueAt..(each.ValueAt + each.Value.Length));
        var chunks = new Chunk[(bounds.Count + ChunkSize - 1) / ChunkSize];
        Parallel.For(0, chunks.Length, i =>
        {
            chunks[i] = new(layouts, Decoded, Undecoded);
            for (var n = i * ChunkSize; n < Math.Min(bounds.Count, (i + 1) * ChunkSize); n++) chunks[i].Add(entities.Span[bounds[n]]);
        });
        return chunks;
    }

    static readonly byte[] Decoded = Maker(true), Undecoded = Maker(false);

    static byte[] Maker(bool decoded) => Json(new JsonObject { ["extractor"] = Extractor, ["engine_tier"] = Tier, ["route"] = Route, ["decoded"] = decoded });

    static void Entities(Chunk[] chunks, Stream to)
    {
        var rows = chunks.SelectMany(c => c.Rows).ToArray();
        var ordinals = Ordinals(rows);
        var tail = new Sink();
        var n = 0;
        to.Write("["u8);
        foreach (var chunk in chunks)
        {
            if (n > 0) to.Write(","u8);
            var from = 0;
            foreach (var row in chunk.Rows)
            {
                to.Write(chunk.Text.Written[from..row.End]);
                from = row.End;
                tail.Cut(0);
                to.Write(tail.Add(",\"stable_id\":\""u8).Add(row.Identity.ToString()).Add($"\",\"stable_id_ordinal\":{ordinals[n++]}}}").Written);
            }
        }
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

    static JsonObject Source(Origin origin) => new()
    {
        ["dwg_path"] = origin.Path,
        ["original_path"] = origin.Path,
        ["dwg_name"] = Path.GetFileName(origin.Path),
        ["format"] = "dwg",
        ["byte_size"] = origin.Bytes,
        ["sha256"] = origin.Sha256,
        ["extracted_at"] = origin.ReadAt.ToString("yyyy-MM-ddTHH:mm:ss.ffffffzzz"),
        ["producer"] = origin.Producer.DeepClone(),
        ["extractor"] = Extractor,
        ["engine_tier"] = Tier
    };

    static (JsonObject, Built) Diagnose(Chunk[] drawn, List<Chunk> defined, Func<string, ReadOnlyMemory<byte>> section)
    {
        var count = drawn.Sum(c => c.Rows.Count);
        var types = new JsonObject();
        foreach (var (type, n) in drawn.SelectMany(c => c.Types)) types[type] = (int?)types[type] + n ?? n;
        var native = JsonNode.Parse(section("coverage").Span)!.AsObject();
        int model = Whole("modelspace_entities"), paper = Whole("paperspace_entities");
        string[] unreadable = [.. drawn.Concat(defined).SelectMany(c => c.Unreadable)];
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

        int Whole(string name) => (int)section(name).Span.Number();
    }

    static JsonArray Strings(IEnumerable<string> values) => [.. values.Select(v => (JsonNode)v)];

    static byte[] Json(JsonNode value) => Encoding.UTF8.GetBytes(value.ToJsonString(Ir.Json.Tight));

    static void Flush(Sink head, Stream to)
    {
        to.Write(head.Written);
        head.Cut(0);
    }
}
