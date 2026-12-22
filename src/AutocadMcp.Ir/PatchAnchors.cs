using System.Text.Json.Nodes;

namespace AutocadMcp.Ir;

public static class PatchAnchors
{
    public const string App = "AUTOCAD_MCP_ANCHOR", OldApp = "ARIADNE_ANCHOR";

    const int Limit = 8192, Piece = 250;

    public static JsonObject Set(string handle, JsonObject body, string author, string[] tags, DateTimeOffset now)
    {
        var envelope = new JsonObject
        {
            ["schema_version"] = 1, ["author_agent"] = Author(author), ["timestamp"] = now.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'+00:00'"),
            ["tags"] = new JsonArray([.. tags.Select(t => (JsonNode)t)]), ["body"] = body.DeepClone(), ["tombstone"] = false
        };
        return Patch("anchor-set", handle, Key("set", handle, author, body, tags), Write(handle, App, Encode(envelope)), Write(handle, OldApp, []));
    }

    public static JsonObject Clear(string handle, string author) =>
        Patch("anchor-clear", handle, Key("clear", handle, Author(author), [], []), Write(handle, App, []), Write(handle, OldApp, []));

    static string Author(string author) => string.IsNullOrWhiteSpace(author) ? throw new ArgumentException("author_agent is required and must be a non-empty string") : author;

    static JsonArray Encode(JsonObject envelope)
    {
        var payload = Digest.Bytes(envelope);
        if (payload.Length > Limit)
            throw new ArgumentException($"anchor payload is {payload.Length} UTF-8 bytes, exceeds the {Limit}-byte size guard (an entity's xdata budget is shared by all applications: keep anchor bodies small)");
        var pieces = Convert.ToBase64String(payload).Chunk(Piece).Select(c => new string(c)).ToArray();
        string[] values = [$"ANCHOR1|n={pieces.Length}|len={payload.Length}|sha256={Digest.Of(payload)}", .. pieces];
        return new([.. values.Select(v => new JsonObject { ["code"] = 1000, ["value"] = v })]);
    }

    static JsonObject Write(string handle, string app, JsonArray values) =>
        new() { ["operation"] = "set_entity_xdata_by_handle", ["args"] = new JsonObject { ["handle"] = handle, ["app_name"] = app, ["values"] = values } };

    static JsonObject Patch(string name, string handle, string key, params JsonNode?[] operations) => new()
    {
        ["schema"] = Names.Of("cad_patch.v1"),
        ["patch_id"] = $"{name}-{handle}",
        ["idempotency_key"] = key,
        ["target_dwg"] = new JsonObject { ["staged_path"] = "staged_output.dwg" },
        ["operations"] = new JsonArray(operations),
        ["postconditions"] = new JsonArray(new JsonObject { ["subject"] = "entity_count", ["op"] = "delta_eq", ["value"] = 0 }),
        ["policy"] = new JsonObject { ["staged_copy"] = true, ["write_mode"] = "write_copy" }
    };

    static string Key(string action, string handle, string author, JsonObject body, string[] tags) =>
        Digest.Of(new JsonArray(action, Probe.Bare(handle), author, body.DeepClone(), new JsonArray([.. tags.Select(t => (JsonNode)t)])));
}
