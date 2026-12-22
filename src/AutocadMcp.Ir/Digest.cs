using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace AutocadMcp.Ir;

public static class Digest
{
    public static string OfFile(string path)
    {
        using var file = Open(path);
        return Convert.ToHexStringLower(SHA256.HashData(file));
    }

    public static async Task<string> OfFileAsync(string path, CancellationToken stop)
    {
        await using var file = Open(path);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(file, stop));
    }

    static FileStream Open(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20, FileOptions.SequentialScan);

    public static string Of(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    public static string Of(JsonNode? value) => Of(Bytes(value));

    public static byte[] Bytes(JsonNode? value) => Encoding.UTF8.GetBytes(Sorted(value)?.ToJsonString(Json.Tight) ?? "null");

    static JsonNode? Sorted(JsonNode? node) => node switch
    {
        JsonObject body => new JsonObject(body.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => KeyValuePair.Create(p.Key, Sorted(p.Value)))),
        JsonArray list => new JsonArray([.. list.Select(Sorted)]),
        _ => node?.DeepClone()
    };
}
