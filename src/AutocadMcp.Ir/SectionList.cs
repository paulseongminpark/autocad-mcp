using System.Buffers.Binary;

namespace AutocadMcp.Ir;

public static class SectionList
{
    const int Front = 0x100, Hidden = 0x80, HeadSize = 0x6C, Counts = 0x14, Row = 0x60, NumberInRow = 0x18, LongestPart = 0x7400;
    const uint Pages = 0x41630E3B, Sections = 0x4163003B;
    static readonly string[] Kinds = ["AC1018", "AC1024", "AC1027", "AC1032"];

    sealed record Found(byte[] Front, byte[] Head, byte[] Pages, byte[] Sections, long End);

    public static string Lacking(string path) => $"AutoCAD itself ends while it opens {Path.GetFileName(path)}, because the file's list of sections does not begin with its empty section 0";

    public static string Mended(string path) => $"{Lacking(path)}; it was read from a temporary copy that has the entry, and the file itself was not changed";

    public static bool IsSound(string path)
    {
        using var file = Open(path);
        return Find(file) is not { } found || Int(found.Sections, 0) == 0 || Int(found.Sections, Counts + NumberInRow) == 0;
    }

    public static void Mend(string path, string to)
    {
        using var from = Open(path);
        var old = Find(from) ?? throw new InvalidDataException($"{path} has no list of sections that can be read");
        var (last, count) = (Int(old.Head, 0x28), Int(old.Sections, 0) + 1);
        var (list, first) = ((byte[])[.. old.Sections[..Counts], .. new byte[Row], .. old.Sections[Counts..]], Counts);
        Put(list, 0, count);
        Put(list, 0x10, count);
        Put(list, first + 0x0C, LongestPart);
        Put(list, first + 0x10, 1);
        Put(list, first + 0x14, 2);

        var sections = SectionListPage.Of(Sections, list);
        var pages = SectionListPage.Of(Pages, Listed(SectionListPage.Of(Pages, Listed(0)).Length));
        var end = old.End + sections.Length + pages.Length;
        var head = (byte[])old.Head.Clone();
        Put(head, 0x28, last + 2);
        PutLong(head, 0x2C, end - Front);
        PutLong(head, 0x34, end);
        Put(head, 0x40, Int(head, 0x40) + 2);
        Put(head, 0x50, last + 2);
        PutLong(head, 0x54, end - pages.Length - Front);
        Put(head, 0x5C, last + 1);
        Put(head, 0x60, last + 2);
        Put(head, 0x68, 0);
        Put(head, 0x68, Crc(head));
        Mask(head);
        head.CopyTo(old.Front, Hidden);

        using var made = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        from.Position = 0;
        from.CopyTo(made);
        made.SetLength(old.End);
        made.Position = 0;
        made.Write(old.Front);
        made.Position = old.End;
        made.Write([.. sections, .. pages, .. head]);

        byte[] Listed(int size)
        {
            byte[] listed = [.. old.Pages, .. new byte[16]];
            Put(listed, old.Pages.Length, last + 1);
            Put(listed, old.Pages.Length + 4, sections.Length);
            Put(listed, old.Pages.Length + 8, last + 2);
            Put(listed, old.Pages.Length + 12, size);
            return listed;
        }
    }

    static FileStream Open(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    static Found? Find(FileStream file)
    {
        try
        {
            var front = SectionListPage.Take(file, 0, Front);
            if (!Kinds.Any(kind => front.AsSpan().StartsWith(System.Text.Encoding.ASCII.GetBytes(kind)))) return null;
            var head = front[Hidden..(Hidden + HeadSize)];
            Mask(head);
            if (!head.AsSpan().StartsWith("AcFssFcAJMB"u8)) return null;
            var pages = SectionListPage.Read(file, Pages, Front + Long(head, 0x54));
            var (at, list) = ((long)Front, 0L);
            for (var i = 0; i < pages.Length;)
            {
                var number = Int(pages, i);
                if (number == Int(head, 0x5C)) list = at;
                at += Int(pages, i + 4);
                i += number < 0 ? 24 : 8;
            }
            return new(front, head, pages, SectionListPage.Read(file, Sections, list), at);
        }
        catch (Exception e) when (e is InvalidDataException or EndOfStreamException or IndexOutOfRangeException or ArgumentException) { return null; }
    }

    static void Mask(byte[] head)
    {
        var seed = 1u;
        for (var i = 0; i < head.Length; i++)
        {
            seed = unchecked(seed * 0x343FD + 0x269EC3);
            head[i] ^= (byte)(seed >> 16);
        }
    }

    static int Crc(byte[] data)
    {
        var crc = uint.MaxValue;
        foreach (var x in data)
        {
            crc ^= x;
            for (var i = 0; i < 8; i++) crc = crc >> 1 ^ (crc & 1) * 0xEDB88320;
        }
        return (int)~crc;
    }

    internal static int Int(byte[] from, int at) => BinaryPrimitives.ReadInt32LittleEndian(from.AsSpan(at));
    internal static void Put(byte[] to, int at, int value) => BinaryPrimitives.WriteInt32LittleEndian(to.AsSpan(at), value);
    static long Long(byte[] from, int at) => BinaryPrimitives.ReadInt64LittleEndian(from.AsSpan(at));
    static void PutLong(byte[] to, int at, long value) => BinaryPrimitives.WriteInt64LittleEndian(to.AsSpan(at), value);
}
