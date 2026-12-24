using System.Text.Json;

namespace AutocadMcp.Engine;

static class Net8
{
    public static IEnumerable<(int Index, T Item)> Index<T>(this IEnumerable<T> items) => items.Select((item, i) => (i, item));

    extension(Convert)
    {
        public static string ToHexStringLower(ReadOnlySpan<byte> bytes) => Convert.ToHexString(bytes).ToLowerInvariant();
    }

    extension(JsonElement)
    {
        public static JsonElement Parse(string json) => JsonSerializer.Deserialize<JsonElement>(json);
        public static JsonElement Parse(byte[] json) => JsonSerializer.Deserialize<JsonElement>(json);
    }
}
