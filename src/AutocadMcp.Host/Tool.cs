using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using AutocadMcp.Ir;

namespace AutocadMcp.Host;

public enum Kind { Text, Whole, Flag, Object, Texts }

public sealed record Arg(string Name, Kind Kind, string Help, bool Required = false, string[]? OneOf = null, string[]? Also = null, string? Default = null, string? Extra = null)
{
    public JsonObject Schema()
    {
        var schema = new JsonObject
        {
            ["type"] = Kind switch { Kind.Text => "string", Kind.Whole => "integer", Kind.Flag => "boolean", Kind.Object => "object", _ => "array" },
            ["description"] = Help
        };
        if (Kind is Kind.Texts) schema["items"] = new JsonObject { ["type"] = "string" };
        if (OneOf is not null) schema["enum"] = new JsonArray([.. OneOf.Select(Value)]);
        if (Default is not null) schema["default"] = Value(Default);
        if (Extra is not null) foreach (var (k, v) in Json.ParseObject(Extra)) schema[k] = v?.DeepClone();
        return schema;
    }

    JsonNode? Value(string text) => Kind is Kind.Text ? JsonValue.Create(text) : Json.Parse(text);
}

public sealed record Tool(string Name, string Summary, Arg[] Args, Func<Call, Task<JsonObject>> Run, string? Rule = null, bool Listed = true)
{
    static readonly ConcurrentDictionary<string, SemaphoreSlim> Turns = new(StringComparer.OrdinalIgnoreCase);

    public JsonObject Schema()
    {
        var schema = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject(Args.Select(a => KeyValuePair.Create(a.Name, (JsonNode?)a.Schema()))),
            ["additionalProperties"] = false
        };
        if (Args.Any(a => a.Required)) schema["required"] = new JsonArray([.. Args.Where(a => a.Required).Select(a => JsonValue.Create(a.Name))]);
        if (Rule is not null) foreach (var (k, v) in Json.ParseObject(Rule)) schema[k] = v?.DeepClone();
        return schema;
    }

    public async Task<JsonObject> Answer(JsonObject given, Services services, CancellationToken stop)
    {
        var call = new Call(this, given, services, stop);
        var missing = Args.Where(a => a.Required && !call.Has(a.Name)).Select(a => a.Name).ToArray();
        if (missing.Length > 0) throw new BadCall($"missing required args: {string.Join(", ", missing)}");
        var unknown = given.Select(g => g.Key).Except(Args.SelectMany(a => (string[])[a.Name, .. a.Also ?? []])).ToArray();
        if (unknown.Length > 0) throw new BadCall($"unknown args: {string.Join(", ", unknown)}; {Name} takes {string.Join(", ", Args.Select(a => a.Name))}");
        if (Args.FirstOrDefault(a => a.Name is "out" or "out_dir") is not { } folder || !call.Has(folder.Name)) return await Run(call);
        var turn = Turns.GetOrAdd(Path.GetFullPath(call.Text(folder.Name)), _ => new(1, 1));
        await turn.WaitAsync(stop);
        try { return await Run(call); }
        finally { turn.Release(); }
    }
}

public sealed class BadCall(string message) : Exception(message);

public sealed class Call(Tool tool, JsonObject given, Services services, CancellationToken stop)
{
    public Services Services => services;
    public CancellationToken Stop => stop;

    public bool Has(string name) => Find(name) switch { null => false, JsonValue v when v.GetValueKind() is JsonValueKind.String => v.GetValue<string>().Length > 0, _ => true };

    public string Text(string name) => Maybe(name) ?? throw new BadCall($"missing required args: {name}");

    public string? Maybe(string name) => Find(name) switch
    {
        null => Default(name),
        JsonValue v when v.GetValueKind() is JsonValueKind.String => v.GetValue<string>(),
        var v => throw Wrong(name, "a string", v)
    };

    public int Whole(string name) => Find(name) is not { } given ? int.Parse(Default(name)!) : given.Whole() ?? throw Wrong(name, "an integer", given);

    public bool Flag(string name) => Find(name) switch
    {
        null => Default(name) == "true",
        JsonValue v when v.GetValueKind() is JsonValueKind.True or JsonValueKind.False => v.GetValue<bool>(),
        var v => throw Wrong(name, "true or false", v)
    };

    public JsonObject? Object(string name) => Find(name) switch
    {
        null => null,
        JsonObject o => o,
        var v => throw Wrong(name, "an object", v)
    };

    public string[]? Texts(string name) => Find(name) switch
    {
        null => null,
        JsonArray a when a.All(v => v?.GetValueKind() is JsonValueKind.String) => [.. a.Select(v => v!.GetValue<string>())],
        var v => throw Wrong(name, "an array of strings", v)
    };

    public JsonNode? Raw(string name) => Find(name);

    JsonNode? Find(string name)
    {
        var arg = Known(name);
        foreach (var key in (string[])[arg.Name, .. arg.Also ?? []])
            if (given.TryGetPropertyValue(key, out var value) && value is not null) return value;
        return null;
    }

    string? Default(string name) => Known(name).Default;

    Arg Known(string name) => Array.Find(tool.Args, a => a.Name == name) ?? throw new InvalidOperationException($"{tool.Name} declares no argument {name}");

    static BadCall Wrong(string name, string wanted, JsonNode got) => new($"{name} must be {wanted}, got {got.GetValueKind()}");
}
