using System.Text.Json;
using System.Text.Json.Nodes;

namespace AutocadMcp.Ir;

sealed record Definition(List<(string Name, Range Value)> Members, List<Range> Entities);

public sealed class GraphAnswer
{
    readonly ReadOnlyMemory<byte> file;
    readonly Dictionary<string, Range> sections = [];

    internal List<Range> Entities { get; private set; } = [];
    internal List<Definition> Definitions { get; } = [];

    public ReadOnlyMemory<byte> Graph { get; private set; }
    public bool HasEntities => sections.ContainsKey("entities");
    public string[] Incomplete => sections.ContainsKey("coverage") && JsonNode.Parse(Section("coverage"))!["incomplete_entities"] is JsonArray handles ? [.. handles.Select(h => (string)h!)] : [];

    public GraphAnswer(ReadOnlyMemory<byte> file)
    {
        this.file = file;
        var reader = new Utf8JsonReader(file.Span, new JsonReaderOptions { MaxDepth = 256 });
        reader.Read();
        while (Next(ref reader))
        {
            var result = reader.ValueTextEquals("result"u8);
            reader.Read();
            if (result) Outline(ref reader); else reader.Skip();
        }
    }

    internal ReadOnlySpan<byte> Section(string name) => sections.TryGetValue(name, out var range) ? file.Span[range] : default;

    internal ReadOnlySpan<byte> At(Range range) => file.Span[range];

    void Outline(ref Utf8JsonReader reader)
    {
        var start = (int)reader.TokenStartIndex;
        while (Next(ref reader))
        {
            var name = reader.GetString()!;
            reader.Read();
            var from = (int)reader.TokenStartIndex;
            if (name == "entities") Entities = Items(ref reader);
            else if (name == "block_definitions")
                while (Next(ref reader)) Definitions.Add(Defined(ref reader));
            else reader.Skip();
            sections[name] = from..(int)reader.BytesConsumed;
        }
        Graph = file[start..(int)reader.BytesConsumed];
    }

    static Definition Defined(ref Utf8JsonReader reader)
    {
        var made = new Definition([], []);
        while (Next(ref reader))
        {
            var name = reader.GetString()!;
            reader.Read();
            var from = (int)reader.TokenStartIndex;
            if (name == "def_entities") made.Entities.AddRange(Items(ref reader));
            else reader.Skip();
            made.Members.Add((name, from..(int)reader.BytesConsumed));
        }
        return made;
    }

    static List<Range> Items(ref Utf8JsonReader reader)
    {
        var items = new List<Range>();
        while (Next(ref reader))
        {
            var from = (int)reader.TokenStartIndex;
            reader.Skip();
            items.Add(from..(int)reader.BytesConsumed);
        }
        return items;
    }

    static bool Next(ref Utf8JsonReader reader) => reader.Read() && reader.TokenType is not (JsonTokenType.EndObject or JsonTokenType.EndArray);
}
