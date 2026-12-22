using System.Text.Json.Nodes;
using AutocadMcp.Ir;

namespace AutocadMcp.Host;

public sealed class Operation(JsonObject record)
{
    public JsonObject Record => record;
    public string Id => (string)record["id"]!;
    public string Family => (string)record["family"]!;
    public string Status => (string)record["status"]!;
    public string Summary => (string)record["summary"]!;
    public string? Reason => (string?)record["reason"];
    public string? Tool => (string?)record["tool"];
    public string? Script => (string?)record["script"];
    public string Needs => (string?)record["needs"] ?? "database";
    public string Mode => (string)record["write_mode"]!;
    public string[] Modes { get; } = [(string)record["write_mode"]!, .. record["also"]?.AsArray().Select(m => (string)m!) ?? []];
}

public sealed class Operations
{
    readonly Dictionary<string, Operation> known;

    Operations(IEnumerable<Operation> all) => known = all.ToDictionary(o => o.Id);

    public IReadOnlyCollection<Operation> All => known.Values;

    public Operation? Find(string id) => known.GetValueOrDefault(id);

    public static Operations Load(string file) => new(Json.ReadObject(file)["operations"]!.AsArray().Select(o => new Operation(o!.AsObject())));
}
