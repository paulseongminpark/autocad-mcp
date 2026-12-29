using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AutocadMcp.Ir;

readonly record struct Fingerprint(UInt128 High, UInt128 Low) : IComparable<Fingerprint>
{
    public int CompareTo(Fingerprint other) => High.CompareTo(other.High) is not 0 and var order ? order : Low.CompareTo(other.Low);

    public static Fingerprint Of(ReadOnlySpan<byte> text)
    {
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(text, hash);
        return new(BinaryPrimitives.ReadUInt128BigEndian(hash), BinaryPrimitives.ReadUInt128BigEndian(hash[16..]));
    }

    public void Write(Sink to) => to.Add($"\"sha256:{High:x32}{Low:x32}\"");
}

sealed class Identity
{
    readonly Sink text = new();
    readonly List<(int Name, int NameEnd, int Value, int ValueEnd)> members = [];

    public Fingerprint Of(ReadOnlySpan<byte> geometry, ReadOnlySpan<byte> kind, ReadOnlySpan<byte> dxf, ReadOnlySpan<byte> type, ReadOnlySpan<byte> space, ReadOnlySpan<byte> layer)
    {
        text.Cut(0);
        text.Add("{\"attributes\":{\"class\":"u8);
        String(type);
        text.Add(",\"space\":"u8);
        String(space);
        text.Add("},\"geometry\":"u8);
        Object(geometry, new Scope(kind, Depth.Geometry));
        text.Add(",\"kind\":{\"dxf_name\":"u8);
        String(dxf);
        text.Add(",\"geometry_kind\":"u8).Add(kind).Add("},\"layer\":"u8);
        String(layer);
        text.Add("}"u8);
        return Fingerprint.Of(text.Written);
    }

    enum Depth { Geometry, Attributes, Inner }

    readonly ref struct Scope(ReadOnlySpan<byte> kind, Depth depth)
    {
        readonly ReadOnlySpan<byte> kind = kind;

        public Scope Under(ReadOnlySpan<byte> name) => new(kind, name.SequenceEqual("attributes"u8) ? Depth.Attributes : Depth.Inner);

        public bool Counts(ReadOnlySpan<byte> name)
        {
            if (name.SequenceEqual("block_record_handle"u8) || name.SequenceEqual("dynamic_evaluated_btr_handle"u8) || name.SequenceEqual("vertex_type"u8)) return false;
            if (depth is Depth.Attributes) return name.SequenceEqual("tag"u8) || name.SequenceEqual("value"u8) || name.SequenceEqual("position"u8) || name.SequenceEqual("height"u8);
            return depth is Depth.Inner || Field.CountsForIdentity(name, kind);
        }
    }

    bool Value(ReadOnlySpan<byte> json, Scope scope)
    {
        switch (json[0])
        {
            case (byte)'{': return Object(json, scope);
            case (byte)'[': return List(json, scope);
            case (byte)'"': String(json); return true;
            case (byte)'t' or (byte)'f' or (byte)'n': text.Add(json); return true;
            default: Number(json); return true;
        }
    }

    bool List(ReadOnlySpan<byte> json, Scope scope)
    {
        var start = text.Length;
        text.Add("["u8);
        var first = text.Length;
        for (var parts = new Parts(json); parts.Next();)
        {
            var before = text.Length;
            if (before > first) text.Add(","u8);
            if (!Value(parts.Value, scope)) text.Cut(before);
        }
        return Close(start, first, "]"u8);
    }

    bool Object(ReadOnlySpan<byte> json, Scope scope)
    {
        var from = members.Count;
        for (var parts = new Parts(json); parts.Next();)
            if (scope.Counts(parts.Name))
            {
                var at = members.Count;
                while (at > from && json[members[at - 1].Name..members[at - 1].NameEnd].SequenceCompareTo(parts.Name) > 0) at--;
                members.Insert(at, (parts.NameAt, parts.NameAt + parts.Name.Length, parts.ValueAt, parts.ValueAt + parts.Value.Length));
            }
        var start = text.Length;
        text.Add("{"u8);
        var first = text.Length;
        for (int i = from, end = members.Count; i < end; i++)
        {
            var (name, nameEnd, value, valueEnd) = members[i];
            var before = text.Length;
            if (before > first) text.Add(","u8);
            text.Add("\""u8).Add(json[name..nameEnd]).Add("\":"u8);
            if (!Value(json[value..valueEnd], scope.Under(json[name..nameEnd]))) text.Cut(before);
        }
        members.RemoveRange(from, members.Count - from);
        return Close(start, first, "}"u8);
    }

    bool Close(int start, int first, ReadOnlySpan<byte> bracket)
    {
        if (text.Length == first)
        {
            text.Cut(start);
            return false;
        }
        text.Add(bracket);
        return true;
    }

    void Number(ReadOnlySpan<byte> json)
    {
        Span<byte> token = stackalloc byte[400];
        text.Add("\""u8).Add(token[..Millionths(json.Number(), token)]).Add("\""u8);
    }

    static int Millionths(double value, Span<byte> token)
    {
        const int Beyond = 80;
        var bits = BitConverter.DoubleToUInt64Bits(Math.Abs(value));
        var fraction = bits & 0xF_FFFF_FFFF_FFFF;
        var exponent = (int)(bits >> 52);
        var (mantissa, shift) = exponent == 0 ? (fraction, 1074) : (fraction | 1UL << 52, 1075 - exponent);
        if (shift <= 0) return Encoding.ASCII.GetBytes(new BigInteger(value).ToString(CultureInfo.InvariantCulture), token);

        var scaled = (UInt128)mantissa * 1_000_000;
        var rounded = shift > Beyond ? 0 : scaled >> shift;
        if (shift <= Beyond)
        {
            var left = scaled - (rounded << shift);
            var half = UInt128.One << (shift - 1);
            if (left > half || left == half && UInt128.IsOddInteger(rounded)) rounded++;
        }
        var length = 0;
        if (value < 0 && rounded != 0) token[length++] = (byte)'-';
        var (whole, rest) = UInt128.DivRem(rounded, 1_000_000);
        ((ulong)whole).TryFormat(token[length..], out var digits, default, CultureInfo.InvariantCulture);
        length += digits;
        if (rest == 0) return length;
        token[length] = (byte)'.';
        ((ulong)rest).TryFormat(token[(length + 1)..], out _, "D6", CultureInfo.InvariantCulture);
        return token[..(length + 7)].TrimEnd((byte)'0').Length;
    }

    void String(ReadOnlySpan<byte> json)
    {
        if (!json.Contains((byte)'\\')) { text.Add(json); return; }
        var reader = new Utf8JsonReader(json);
        reader.Read();
        var plain = new byte[json.Length];
        plain = plain[..reader.CopyString(plain)];
        text.Add("\""u8);
        foreach (var c in plain)
            _ = c switch
            {
                (byte)'"' => text.Add("\\\""u8),
                (byte)'\\' => text.Add("\\\\"u8),
                (byte)'\n' => text.Add("\\n"u8),
                (byte)'\r' => text.Add("\\r"u8),
                (byte)'\t' => text.Add("\\t"u8),
                (byte)'\f' => text.Add("\\f"u8),
                (byte)'\b' => text.Add("\\b"u8),
                < 0x20 => text.Add($"\\u{c:x4}"),
                _ => text.Add([c])
            };
        text.Add("\""u8);
    }
}
