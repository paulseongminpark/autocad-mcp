using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AutocadMcp.Ir;

public static class Anchors
{
    public const string App = "AUTOCAD_MCP_ANCHOR";
    public const string Header = "ANCHOR1";
    public const int Version = 1;

    static readonly string[] Accepted = [App, "ARIADNE_ANCHOR"];
    static readonly UTF8Encoding Utf8 = new(false, true);

    public static JsonObject Get(JsonElement ir, string handle)
    {
        foreach (var entity in Entities(ir))
        {
            if (Text(entity, "handle") != handle) continue;
            if (Block(entity) is not { } block) return Missing(handle, $"entity carries no {string.Join(" or ", Accepted)} xdata block");
            try
            {
                var envelope = Decode(block);
                return Cleared(envelope)
                    ? Missing(handle, "anchor was cleared (tombstone)")
                    : new JsonObject { ["status"] = "ok", ["handle"] = handle, ["anchor"] = envelope };
            }
            catch (FormatException e) { return new JsonObject { ["status"] = "malformed", ["handle"] = handle, ["reason"] = e.Message }; }
        }
        return Missing(handle, "no entity with this handle in the IR");
    }

    public static JsonObject List(JsonElement ir)
    {
        var live = new JsonArray();
        var malformed = new JsonArray();
        foreach (var entity in Entities(ir))
        {
            if (Block(entity) is not { } block) continue;
            var handle = Text(entity, "handle");
            JsonObject envelope;
            try { envelope = Decode(block); }
            catch (FormatException e)
            {
                malformed.Add((JsonNode)new JsonObject { ["handle"] = handle, ["reason"] = e.Message });
                continue;
            }
            if (Cleared(envelope)) continue;
            var found = new JsonObject { ["handle"] = handle, ["class"] = Text(entity, "class") };
            foreach (var key in (string[])["author_agent", "timestamp", "tags", "body"]) found[key] = envelope[key]?.DeepClone();
            live.Add((JsonNode)found);
        }
        return new JsonObject { ["status"] = "ok", ["count"] = live.Count, ["anchors"] = live, ["malformed_count"] = malformed.Count, ["malformed"] = malformed };
    }

    static JsonObject Missing(string handle, string reason) => new() { ["status"] = "not_found", ["handle"] = handle, ["reason"] = reason };

    static IEnumerable<JsonElement> Entities(JsonElement ir) =>
        ir.ValueKind is JsonValueKind.Object && ir.TryGetProperty("entities", out var all) && all.ValueKind is JsonValueKind.Array
            ? all.EnumerateArray().Where(e => e.ValueKind is JsonValueKind.Object)
            : [];

    static string? Text(JsonElement owner, string name) =>
        owner.ValueKind is JsonValueKind.Object && owner.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.String ? v.GetString() : null;

    static JsonElement? Block(JsonElement entity)
    {
        if (!entity.TryGetProperty("xdata", out var blocks) || blocks.ValueKind is not JsonValueKind.Array) return null;
        foreach (var app in Accepted)
            foreach (var block in blocks.EnumerateArray())
                if (string.Equals(Text(block, "app"), app, StringComparison.OrdinalIgnoreCase)) return block;
        return null;
    }

    static JsonElement[] Items(JsonElement block)
    {
        foreach (var key in (string[])["rows", "items"])
            if (block.TryGetProperty(key, out var items) && items.ValueKind is JsonValueKind.Array)
                return [.. items.EnumerateArray()];
        return [];
    }

    static JsonObject Decode(JsonElement block)
    {
        var items = Items(block);
        if (items.Length == 0) throw new FormatException($"no xdata items for app '{Text(block, "app")}'");
        var header = Text(items[0], "value");
        if (header is null || !header.StartsWith(Header + "|", StringComparison.Ordinal))
            throw new FormatException($"unrecognized or missing anchor chunk header: '{header}'");
        var fields = new Dictionary<string, string>();
        foreach (var part in header[(Header.Length + 1)..].Split('|'))
        {
            var at = part.IndexOf('=');
            if (at < 0) throw new FormatException($"malformed anchor header field '{part}' in '{header}'");
            fields[part[..at]] = part[(at + 1)..];
        }
        if (!fields.TryGetValue("n", out var count) || !int.TryParse(count, out var n)
            || !fields.TryGetValue("len", out var size) || !int.TryParse(size, out var length)
            || !fields.TryGetValue("sha256", out var sha))
            throw new FormatException($"malformed anchor header '{header}'");
        if (n < 0) throw new FormatException($"anchor header has an invalid chunk count n={n}");
        if (items.Length - 1 < n) throw new FormatException($"anchor header declares n={n} chunks but only {items.Length - 1} chunk item(s) are present (truncated xdata)");
        byte[] payload;
        try { payload = Convert.FromBase64String(string.Concat(items.Skip(1).Take(n).Select(i => Text(i, "value")))); }
        catch (FormatException e) { throw new FormatException($"reassembled anchor payload is not valid base64: {e.Message}"); }
        if (payload.Length != length) throw new FormatException($"reassembled anchor body is {payload.Length} bytes, header declares len={length} (truncated or corrupted xdata)");
        if (Convert.ToHexStringLower(SHA256.HashData(payload)) != sha) throw new FormatException("anchor body sha256 mismatch: corrupted or tampered xdata");
        JsonNode? envelope;
        try { envelope = Json.Parse(Utf8.GetString(payload)); }
        catch (Exception e) when (e is JsonException or ArgumentException) { throw new FormatException($"reassembled anchor body is not valid JSON: {e.Message}"); }
        var version = (envelope as JsonObject)?["schema_version"];
        if (version?.GetValueKind() is not JsonValueKind.Number || (double)version != Version)
            throw new FormatException($"unrecognized anchor envelope schema_version={version?.ToJsonString() ?? "none"} (expected {Version})");
        return (JsonObject)envelope!;
    }

    static bool Cleared(JsonObject envelope) => envelope["tombstone"] is { } mark && mark.GetValueKind() is not JsonValueKind.False
        && mark.ToJsonString() is not ("0" or "\"\"" or "[]" or "{}");
}
