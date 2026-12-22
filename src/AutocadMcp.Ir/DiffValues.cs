using System.Globalization;
using System.Text;
using System.Text.Json;

namespace AutocadMcp.Ir;

static class DiffValues
{
    static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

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

    public static bool Same(JsonElement a, JsonElement b)
    {
        if (a.Absent() || b.Absent()) return a.Absent() && b.Absent();
        if (a.ValueKind != b.ValueKind) return false;
        switch (a.ValueKind)
        {
            case JsonValueKind.Number: return a.GetDouble() == b.GetDouble();
            case JsonValueKind.String: return JsonElement.DeepEquals(a, b);
            case JsonValueKind.Array:
                if (a.GetArrayLength() != b.GetArrayLength()) return false;
                using (var others = b.EnumerateArray())
                    foreach (var item in a.EnumerateArray())
                        if (!others.MoveNext() || !Same(item, others.Current)) return false;
                return true;
            case JsonValueKind.Object:
                if (a.GetPropertyCount() != b.GetPropertyCount()) return false;
                foreach (var property in a.EnumerateObject())
                    if (!b.TryGetProperty(property.Name, out var other) || !Same(property.Value, other)) return false;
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
                into.Append(raw is null || raw.AsSpan().IndexOfAny('.', 'e', 'E') >= 0 ? Real(value.GetDouble()) : raw == "-0" ? "0" : raw);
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

    public static string Real(double value)
    {
        if (value == 0) return double.IsNegative(value) ? "-0.0" : "0.0";
        var text = value.ToString("R", Invariant);
        var sign = text[0] == '-' ? "-" : "";
        var body = text.AsSpan(sign.Length);
        var e = body.IndexOf('E');
        var exponent = e < 0 ? 0 : int.Parse(body[(e + 1)..], NumberStyles.AllowLeadingSign, Invariant);
        var mantissa = (e < 0 ? body : body[..e]).ToString();
        var dot = mantissa.IndexOf('.');
        var point = dot < 0 ? mantissa.Length : dot;
        var all = mantissa.Replace(".", "");
        var digits = all.TrimStart('0');
        point += exponent - (all.Length - digits.Length);
        digits = digits.TrimEnd('0');
        var scientific = point - 1;
        if (scientific is < -4 or >= 16)
            return $"{sign}{digits[0]}{(digits.Length > 1 ? "." + digits[1..] : "")}e{(scientific < 0 ? '-' : '+')}{Math.Abs(scientific).ToString("00", Invariant)}";
        if (point <= 0) return $"{sign}0.{new string('0', -point)}{digits}";
        return point >= digits.Length ? $"{sign}{digits}{new string('0', point - digits.Length)}.0" : $"{sign}{digits[..point]}.{digits[point..]}";
    }

    public static double Round(double value, int places) =>
        double.Parse(value.ToString(places == 6 ? "F6" : "F" + places.ToString(Invariant), Invariant), Invariant);
}
