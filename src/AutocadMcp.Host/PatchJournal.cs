using System.Text.Json.Nodes;
using AutocadMcp.Ir;

namespace AutocadMcp.Host;

public sealed class PatchJournal(PatchFolder folder, JsonNode? id, JsonObject? applied)
{
    readonly JsonArray steps = [], artifacts = [];
    readonly JsonObject facts = [];
    readonly string started = Now();

    public JsonObject? Applied { get; private set; } = applied;
    public JsonObject? Original { get; set; }
    public JsonNode? Postconditions { get; set; }

    public JsonNode? this[string fact] { set => facts[fact] = value?.DeepClone(); }

    public void Step(string name, string status, params ReadOnlySpan<(string Name, JsonNode? Value)> fields)
    {
        var step = new JsonObject { ["step"] = name, ["status"] = status, ["at"] = Now() };
        foreach (var (field, value) in fields)
            if (value is not null) step[field] = value;
        steps.Add((JsonNode)step);
    }

    public void Keep(string kind, string file) => artifacts.Add((JsonNode)new JsonObject { ["kind"] = kind, ["ref"] = file });

    public void Commit(JsonObject receipt)
    {
        Applied = receipt;
        Save(null);
    }

    public void Save(string? status) => Json.Save(new JsonObject
    {
        ["schema"] = Names.Of("cad_patch.journal.v1"), ["patch_id"] = id?.DeepClone(), ["started_at"] = started, ["finished_at"] = status is null ? null : Now(), ["out_dir"] = folder.Root,
        ["result_status"] = status, ["steps"] = steps.DeepClone(), ["applied"] = Applied?.DeepClone(), ["original_unchanged"] = Original?.DeepClone(),
        ["original"] = Original is null ? null : new JsonObject(Original.Where(p => p.Key != "unchanged").Select(p => KeyValuePair.Create(p.Key, p.Value?.DeepClone()))),
        ["postconditions"] = Postconditions?.DeepClone()
    }, folder.Journal);

    public JsonObject Finish(PatchEnd end)
    {
        var result = new JsonObject
        {
            ["schema"] = Names.Of("cad_patch.result.v1"), ["status"] = end.Status, ["patch_id"] = id?.DeepClone(), ["out_dir"] = folder.Root,
            ["original_unchanged"] = Original?.DeepClone(), ["journal"] = folder.Journal, ["artifacts"] = artifacts.DeepClone()
        };
        if (end.Reason is not null) result["reason"] = end.Reason;
        foreach (var (name, value) in facts) result[name] = value?.DeepClone();
        Save(end.Status);
        Json.Save(result, folder.Result);
        return result;
    }

    static string Now() => DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'+00:00'");
}
