using System.Text;
using System.Text.Json;

namespace AutocadMcp.Ir;

sealed class Sink
{
    byte[] bytes = new byte[1 << 12];
    byte last;

    public int Length { get; private set; }
    public ReadOnlySpan<byte> Written => bytes.AsSpan(0, Length);

    public void Cut(int length)
    {
        Length = length;
        last = length > 0 ? bytes[length - 1] : default;
    }

    public void Pour(Stream to)
    {
        to.Write(Written);
        Length = 0;
    }

    public Sink Add(ReadOnlySpan<byte> text)
    {
        if (bytes.Length - Length < text.Length) Array.Resize(ref bytes, Math.Max(bytes.Length * 2, Length + text.Length));
        if (text.IsEmpty) return this;
        text.CopyTo(bytes.AsSpan(Length));
        Length += text.Length;
        last = text[^1];
        return this;
    }

    public Sink Add(string text) => Add(Encoding.UTF8.GetBytes(text));

    public Sink Name(ReadOnlySpan<byte> name)
    {
        if (last is not (0 or (byte)'{')) Add(","u8);
        return Add("\""u8).Add(name).Add("\":"u8);
    }

    public Sink Member(ReadOnlySpan<byte> name, ReadOnlySpan<byte> value) => Name(name).Add(value);

    public Sink Item(ReadOnlySpan<byte> value)
    {
        if (last is not (0 or (byte)'[')) Add(","u8);
        return Add(value);
    }

    public Sink Float(double value)
    {
        Span<byte> token = stackalloc byte[32];
        value.TryFormat(token, out var length, default, System.Globalization.CultureInfo.InvariantCulture);
        return Float(token[..length]);
    }

    public Sink Float(ReadOnlySpan<byte> token)
    {
        if (token.ContainsAny(".eE"u8)) return Add(token);
        return token.SequenceEqual("-0"u8) ? Add("0.0"u8) : Add(token).Add(".0"u8);
    }

    public bool Floats(ReadOnlySpan<byte> json)
    {
        var whole = true;
        for (var i = 0; i < json.Length;)
        {
            var end = i + 1;
            switch (json[i])
            {
                case (byte)'"':
                    while (json[end] != '"') end += json[end] == '\\' ? 2 : 1;
                    Add(json[i..++end]);
                    break;
                case (byte)'-' or (>= (byte)'0' and <= (byte)'9'):
                    while (end < json.Length && json[end] is not ((byte)',' or (byte)']' or (byte)'}')) end++;
                    Float(json[i..end]);
                    break;
                case (byte)'n':
                    whole = false;
                    goto default;
                default:
                    Add(json[i..end]);
                    break;
            }
            i = end;
        }
        return whole;
    }
}

ref struct Parts(ReadOnlySpan<byte> json)
{
    readonly ReadOnlySpan<byte> json = json;
    Utf8JsonReader reader = new(json, new JsonReaderOptions { MaxDepth = 256 });

    public ReadOnlySpan<byte> Name { get; private set; }
    public ReadOnlySpan<byte> Value { get; private set; }
    public int NameAt { get; private set; }
    public int ValueAt { get; private set; }

    public bool Next()
    {
        if (reader.TokenType is JsonTokenType.None) reader.Read();
        reader.Read();
        if (reader.TokenType is JsonTokenType.EndObject or JsonTokenType.EndArray) return false;
        if (reader.TokenType is JsonTokenType.PropertyName)
        {
            Name = reader.ValueSpan;
            NameAt = (int)reader.TokenStartIndex + 1;
            reader.Read();
        }
        ValueAt = (int)reader.TokenStartIndex;
        reader.Skip();
        Value = json[ValueAt..(int)reader.BytesConsumed];
        return true;
    }
}

static class Slices
{
    extension(ReadOnlySpan<byte> json)
    {
        public bool IsNull => json.SequenceEqual("null"u8);
        public bool IsNothing => json.IsNull || json.SequenceEqual("\"\""u8) || json.SequenceEqual("[]"u8);

        public ReadOnlySpan<byte> Member(ReadOnlySpan<byte> name)
        {
            for (var parts = new Parts(json); parts.Next();)
                if (parts.Name.SequenceEqual(name)) return parts.Value;
            return default;
        }

        public string Text() => JsonElement.Parse(json).GetString()!;
        public double Number() => double.Parse(json, System.Globalization.CultureInfo.InvariantCulture);
    }
}
