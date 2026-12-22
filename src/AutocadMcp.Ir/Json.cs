using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AutocadMcp.Ir;

public static class Json
{
    public static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    public static readonly JsonSerializerOptions Tight = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static readonly JsonWriterOptions PrettyWriter = new() { Indented = true, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    static readonly JsonDocumentOptions Strict = new() { MaxDepth = 256, AllowDuplicateProperties = false };

    public static JsonDocument Open(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20);
        return JsonDocument.Parse(file, Strict);
    }

    public static JsonNode? Parse(string text) => JsonNode.Parse(text, documentOptions: Strict);

    public static JsonObject ParseObject(string text) =>
        Parse(text) as JsonObject ?? throw new JsonException("a JSON object is required");

    public static JsonObject ReadObject(string path) =>
        ParseObject(File.ReadAllText(path));

    public static void Save(JsonNode value, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var made = $"{path}.{Guid.NewGuid():N}.tmp";
        File.WriteAllText(made, value.ToJsonString(Pretty) + "\n");
        File.Move(made, path, true);
    }
}
