using System.Globalization;
using System.Text;
using System.Text.Json;

namespace AutocadMcp.Ir;

static class DiffValues
{
    static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    const double LastDigits = 1e-14;

    public static JsonElement Get(this JsonElement of, string name) =>
        of.ValueKind is JsonValueKind.Object && of.TryGetProperty(name, out var value) ? value : default;

    public static bool Absent(this JsonElement value) => value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null;

    public static string? Str(this JsonElement value) => value.ValueKind is JsonValueKind.String ? value.GetString() : null;

    public static bool Truthy(this JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.Number => value.GetDouble() != 0,
        JsonValueKind.String => !value.ValueEquals(""),
        JsonValueKind.Array => value.GetArrayLength() > 0,
        JsonValueKind.Object => value.GetPropertyCount() > 0,
        _ => false
    };

    public static bool Same(JsonElement a, JsonElement b) => Same(a, b, LastDigits);

    public static bool Near(JsonElement a, JsonElement b) => Same(a, b, 1e-9);

    static bool Same(JsonElement a, JsonElement b, double tolerance)
    {
        if (a.Absent() || b.Absent()) return a.Absent() && b.Absent();
        if (a.ValueKind != b.ValueKind) return false;
        switch (a.ValueKind)
        {
            case JsonValueKind.Number: return a.GetDouble() is var x && b.GetDouble() is var y && (x == y || Math.Abs(x - y) <= tolerance * Math.Max(Math.Abs(x), Math.Abs(y)));
            case JsonValueKind.String: return JsonElement.DeepEquals(a, b);
            case JsonValueKind.Array:
                if (a.GetArrayLength() != b.GetArrayLength()) return false;
                using (var others = b.EnumerateArray())
                    foreach (var item in a.EnumerateArray())
                        if (!others.MoveNext() || !Same(item, others.Current, tolerance)) return false;
                return true;
            case JsonValueKind.Object:
                if (a.GetPropertyCount() != b.GetPropertyCount()) return false;
                foreach (var property in a.EnumerateObject())
                    if (!b.TryGetProperty(property.Name, out var other) || !Same(property.Value, other, tolerance)) return false;
                return true;
            default: return true;
        }
    }

    public static void Canonical(StringBuilder into, JsonElement value, bool everyNumberReal = false)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                into.Append('[');
                var first = true;
                foreach (var property in value.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    into.Append(first ? "[" : ", [");
                    Quote(into, property.Name);
                    into.Append(", ");
                    Canonical(into, property.Value, everyNumberReal);
                    into.Append(']');
                    first = false;
                }
                into.Append(']');
                break;
            case JsonValueKind.Array:
                into.Append('[');
                var at = 0;
                foreach (var item in value.EnumerateArray())
                {
                    if (at++ > 0) into.Append(", ");
                    Canonical(into, item, everyNumberReal);
                }
                into.Append(']');
                break;
            case JsonValueKind.String: Quote(into, value.GetString()!); break;
            case JsonValueKind.Number:
                var raw = everyNumberReal ? null : value.GetRawText();
                into.Append(raw is null || raw.AsSpan().IndexOfAny('.', 'e', 'E') >= 0 ? SortedJson.Float(value.GetDouble()) : raw == "-0" ? "0" : raw);
                break;
            case JsonValueKind.True: into.Append("true"); break;
            case JsonValueKind.False: into.Append("false"); break;
            default: into.Append("null"); break;
        }
    }

    public static void Quote(StringBuilder into, string text)
    {
        into.Append('"');
        foreach (var c in text)
            _ = c switch
            {
                '"' => into.Append("\\\""),
                '\\' => into.Append("\\\\"),
                '\n' => into.Append("\\n"),
                '\r' => into.Append("\\r"),
                '\t' => into.Append("\\t"),
                '\b' => into.Append("\\b"),
                '\f' => into.Append("\\f"),
                < ' ' => into.Append("\\u").Append(((int)c).ToString("x4", Invariant)),
                _ => into.Append(c)
            };
        into.Append('"');
    }

    public static double Round(double value, int places) =>
        double.Parse(value.ToString(places == 6 ? "F6" : "F" + places.ToString(Invariant), Invariant), Invariant);
}
