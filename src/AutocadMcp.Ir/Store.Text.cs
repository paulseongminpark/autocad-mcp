using System.Buffers;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace AutocadMcp.Ir;

public sealed class SortedJson
{
    readonly ArrayBufferWriter<byte> buffer = new(4096);

    public ReadOnlySpan<byte> Of(JsonElement value)
    {
        buffer.ResetWrittenCount();
        Value(value);
        return buffer.WrittenSpan;
    }

    public ReadOnlySpan<byte> Of(IEnumerable<JsonProperty> members)
    {
        buffer.ResetWrittenCount();
        Members(members);
        return buffer.WrittenSpan;
    }

    void Value(JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                Members(value.EnumerateObject());
                break;
            case JsonValueKind.Array:
                buffer.Write("["u8);
                var first = true;
                foreach (var item in value.EnumerateArray())
                {
                    if (!first) buffer.Write(", "u8);
                    first = false;
                    Value(item);
                }
                buffer.Write("]"u8);
                break;
            case JsonValueKind.String:
                var raw = JsonMarshal.GetRawUtf8Value(value);
                if (raw.Contains((byte)'\\')) Text(value.GetString()!);
                else buffer.Write(raw);
                break;
            case JsonValueKind.Number:
                Number(JsonMarshal.GetRawUtf8Value(value));
                break;
            default:
                buffer.Write(value.ValueKind switch { JsonValueKind.True => "true"u8, JsonValueKind.False => "false"u8, _ => "null"u8 });
                break;
        }
    }

    void Members(IEnumerable<JsonProperty> members)
    {
        var sorted = members.Select(m => (m.Name, m.Value)).ToList();
        sorted.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        buffer.Write("{"u8);
        for (var i = 0; i < sorted.Count; i++)
        {
            if (i > 0) buffer.Write(", "u8);
            Text(sorted[i].Name);
            buffer.Write(": "u8);
            Value(sorted[i].Value);
        }
        buffer.Write("}"u8);
    }

    void Text(string text)
    {
        buffer.Write("\""u8);
        var plain = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c >= ' ' && c != '"' && c != '\\') continue;
            Encoding.UTF8.GetBytes(text.AsSpan(plain, i - plain), buffer);
            plain = i + 1;
            switch (c)
            {
                case '"': buffer.Write("\\\""u8); break;
                case '\\': buffer.Write("\\\\"u8); break;
                case '\b': buffer.Write("\\b"u8); break;
                case '\t': buffer.Write("\\t"u8); break;
                case '\n': buffer.Write("\\n"u8); break;
                case '\f': buffer.Write("\\f"u8); break;
                case '\r': buffer.Write("\\r"u8); break;
                default: Encoding.UTF8.GetBytes($"\\u{(int)c:x4}", buffer); break;
            }
        }
        Encoding.UTF8.GetBytes(text.AsSpan(plain), buffer);
        buffer.Write("\""u8);
    }

    void Number(ReadOnlySpan<byte> raw)
    {
        if (raw.IndexOfAny((byte)'.', (byte)'e', (byte)'E') < 0)
        {
            buffer.Write(raw.SequenceEqual("-0"u8) ? "0"u8 : raw);
            return;
        }
        Encoding.ASCII.GetBytes(Float(double.Parse(raw, CultureInfo.InvariantCulture)), buffer);
    }

    public static string Float(double value)
    {
        if (double.IsInfinity(value)) return value > 0 ? "Infinity" : "-Infinity";
        if (double.IsNaN(value)) return "NaN";
        var shortest = value.ToString("R", CultureInfo.InvariantCulture);
        var sign = shortest.StartsWith('-') ? "-" : "";
        var at = shortest.IndexOf('E');
        var mantissa = shortest[sign.Length..(at < 0 ? shortest.Length : at)];
        var point = mantissa.IndexOf('.') is >= 0 and var dot ? dot : mantissa.Length;
        var all = mantissa.Replace(".", "");
        var digits = all.TrimStart('0');
        var scale = point - (all.Length - digits.Length) + (at < 0 ? 0 : int.Parse(shortest.AsSpan(at + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture));
        digits = digits.TrimEnd('0');
        if (digits.Length == 0) return sign + "0.0";
        var exponent = scale - 1;
        if (exponent < -4 || exponent >= 16)
            return $"{sign}{digits[..1]}{(digits.Length > 1 ? "." + digits[1..] : "")}e{(exponent < 0 ? '-' : '+')}{Math.Abs(exponent):00}";
        if (scale <= 0) return $"{sign}0.{new string('0', -scale)}{digits}";
        if (scale >= digits.Length) return $"{sign}{digits}{new string('0', scale - digits.Length)}.0";
        return $"{sign}{digits[..scale]}.{digits[scale..]}";
    }
}
