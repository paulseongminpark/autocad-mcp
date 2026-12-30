using System.Text;

namespace AutocadMcp.Ir;

public static class OleFrameRecords
{
    const int Head = 110, Mark = 0x5580, Entity = 0, Handle = 5, Size = 90, Class = 100, Bytes = 310, Xdata = 1000;

    static ReadOnlySpan<byte> Kind => "OLE2FRAME"u8;

    public static string? Unreadable(string drawing)
    {
        if (!Path.GetExtension(drawing).Equals(".dxf", StringComparison.OrdinalIgnoreCase) || new FileInfo(drawing).Length > Array.MaxLength) return null;
        var file = File.ReadAllBytes(drawing);
        var binary = file.AsSpan().StartsWith("AutoCAD Binary DXF"u8);
        var empty = new List<string>();
        for (int at = 0, step; (step = file.AsSpan(at).IndexOf(Kind)) >= 0;)
        {
            var before = file.AsSpan(0, at + step);
            at += step;
            var begins = binary ? before.EndsWith("\0\0"u8) : before.TrimEnd("\r\n"u8) is var lines && lines[(lines.LastIndexOf((byte)'\n') + 1)..].Trim((byte)' ').SequenceEqual("0"u8);
            Text(file, ref at, binary);
            if (begins && WithoutData(file, at, binary) is { } handle) empty.Add(handle);
        }
        return empty.Count == 0 ? null : $"AutoCAD itself ends while it reads {Path.GetFileName(drawing)}, because its OLE frame {string.Join(", ", empty)} has no data; use the DWG that it was made from";
    }

    static string? WithoutData(byte[] file, int at, bool binary)
    {
        var (handle, size, data) = ("", 0, new List<byte>());
        while (at < file.Length)
        {
            var code = binary ? (int)Number(file, ref at, 2) : int.TryParse(Text(file, ref at, false), out var read) ? read : Entity;
            if (code is Entity or >= Xdata) break;
            if (code == Bytes) data.AddRange(binary ? Chunk(file, ref at) : FromHex(Text(file, ref at, false)));
            else if (binary && Width(code) is > 0 and var width) { if (Number(file, ref at, width) is var number && code == Size) size = (int)number; }
            else if (Text(file, ref at, binary) is var text)
            {
                if (code == Handle) handle = text;
                if (code == Size) _ = int.TryParse(text, out size);
                if (code == Class) data.Clear();
            }
        }
        return Math.Min(size, data.Count) < Head || (data[0] | data[1] << 8) != Mark ? handle : null;
    }

    static string Text(byte[] file, ref int at, bool binary)
    {
        var rest = file.AsSpan(at);
        var length = rest.IndexOf(binary ? (byte)0 : (byte)'\n') is >= 0 and var end ? end : rest.Length;
        at = Math.Min(at + length + 1, file.Length);
        return Encoding.Latin1.GetString(rest[..length]).Trim();
    }

    static long Number(byte[] file, ref int at, int width)
    {
        var number = 0L;
        for (var i = 0; i < width && at < file.Length; i++) number |= (long)file[at++] << 8 * i;
        return number;
    }

    static byte[] Chunk(byte[] file, ref int at)
    {
        var from = at + 1;
        at = Math.Min(from + (int)Number(file, ref at, 1), file.Length);
        return file[Math.Min(from, at)..at];
    }

    static byte[] FromHex(string text) => text.Length % 2 == 0 && text.All(char.IsAsciiHexDigit) ? Convert.FromHexString(text) : [];

    static int Width(int code) => code switch
    {
        >= 10 and < 60 or >= 110 and < 150 or >= 160 and < 170 or >= 210 and < 240 or >= 460 and < 470 => 8,
        >= 60 and < 80 or >= 170 and < 180 or >= 270 and < 290 or >= 370 and < 390 or >= 400 and < 410 => 2,
        >= 90 and < 100 or >= 420 and < 430 or >= 440 and < 460 => 4,
        >= 290 and < 300 => 1,
        _ => 0
    };
}
