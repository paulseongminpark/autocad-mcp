using System.Text.Json;

namespace AutocadMcp.Engine;

sealed class Trail
{
    const string Step = "$step";
    readonly List<byte[]?> results = [];

    public bool Alone { get; init; }
    public bool OnlyReads { get; init; }
    public Promises Promises { get; } = new();

    public void Add(byte[]? result) => results.Add(result);

    public JsonElement Fill(JsonElement args) =>
        args.ValueKind == JsonValueKind.Object && args.GetRawText().Contains($"\"{Step}\"") ? JsonSerializer.SerializeToElement(Walk(args)) : args;

    object Walk(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Object when value.TryGetProperty(Step, out var step) => Find(step, value),
        JsonValueKind.Object => value.EnumerateObject().Select(p => KeyValuePair.Create(p.Name, Walk(p.Value))).ToDictionary(),
        JsonValueKind.Array => value.EnumerateArray().Select(Walk).ToArray(),
        _ => value
    };

    JsonElement Find(JsonElement step, JsonElement link)
    {
        if (step.ValueKind != JsonValueKind.Number || !step.TryGetInt32(out var index) || index < 0 || index >= results.Count)
            throw Unknown(link, $"it names no earlier step; {results.Count} ran before this one");
        if (results[index] is not { } text) throw Unknown(link, $"step {index} left no result in this order");
        var at = link.TryGetProperty("at", out var path) && path.ValueKind == JsonValueKind.String ? path.GetString()! : "handle";
        var found = JsonElement.Parse(text);
        foreach (var part in at.Split('.'))
            found = found.ValueKind switch
            {
                JsonValueKind.Object when found.TryGetProperty(part, out var member) => member,
                JsonValueKind.Array when int.TryParse(part, out var item) && item >= 0 && item < found.GetArrayLength() => found[item],
                _ => throw Unknown(link, $"the result of step {index} has no '{at}'")
            };
        return found;
    }

    static OpError Unknown(JsonElement link, string why) => new("STEP_NOT_FOUND", $"{link.GetRawText()}: {why}");
}
