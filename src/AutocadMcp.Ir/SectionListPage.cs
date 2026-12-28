using static AutocadMcp.Ir.SectionList;

namespace AutocadMcp.Ir;

static class SectionListPage
{
    const int Head = 0x14, Unit = 0x20, Shortest = 0x12, Most = 0xFF;

    public static byte[] Take(FileStream file, long at, int size)
    {
        if (at < 0 || size < 0 || at + size > file.Length) throw new EndOfStreamException();
        var bytes = new byte[size];
        file.Position = at;
        file.ReadExactly(bytes);
        return bytes;
    }

    public static byte[] Read(FileStream file, uint kind, long at)
    {
        var head = Take(file, at, Head);
        var packed = Take(file, at + Head, Int(head, 8));
        var (told, size) = (Int(head, 0x10), Int(head, 4));
        Put(head, 0x10, 0);
        if ((uint)Int(head, 0) != kind || size < 0 || size > file.Length * 0x100 || Sum(Sum(0, head), packed) != (uint)told) throw new InvalidDataException();
        return Unpack(packed, new byte[size]);
    }

    public static byte[] Of(uint kind, byte[] plain)
    {
        var longer = (plain.Length - Shortest - 1) / Most;
        byte[] packed = [0, .. new byte[longer], (byte)(plain.Length - Shortest - longer * Most), .. plain, 0x11, 0, 0];
        var head = new byte[Head];
        Put(head, 0, (int)kind);
        Put(head, 4, plain.Length);
        Put(head, 8, packed.Length);
        Put(head, 0x0C, 2);
        Put(head, 0x10, (int)Sum(Sum(0, head), packed));
        return [.. head, .. packed, .. new byte[(Unit - (Head + packed.Length) % Unit) % Unit]];
    }

    static byte[] Unpack(byte[] from, byte[] to)
    {
        var (i, made) = (0, 0);
        int op = from[i++];
        if (op < 0x10) Literal(Run(op));
        while (op != 0x11)
        {
            int count, back, tail;
            if (op >= 0x40) (count, back, tail) = ((op >> 4) - 1, from[i++] << 2 | (op & 12) >> 2, op & 3);
            else
            {
                (count, var far) = op >= 0x20 ? ((op & 0x1F) > 0 ? (op & 0x1F) + 2 : More() + 0x21, 0) : ((op & 7) > 0 ? (op & 7) + 2 : More() + 9, 0x3FFF + ((op & 8) << 11));
                int low = from[i++];
                (back, tail) = ((low >> 2 | from[i++] << 6) + far, low & 3);
            }
            for (var end = made + count; made < end; made++) to[made] = to[made - back - 1];
            if (tail > 0) Literal(tail);
            else if ((op = from[i++]) < 0x10) Literal(Run(op));
        }
        return made == to.Length ? to : throw new InvalidDataException();

        int Run(int given) => given == 0 ? More() + Shortest : given + 3;

        int More()
        {
            var total = 0;
            while (from[i] == 0) (i, total) = (i + 1, total + Most);
            return total + from[i++];
        }

        void Literal(int count)
        {
            from.AsSpan(i, count).CopyTo(to.AsSpan(made));
            (i, made) = (i + count, made + count);
            op = from[i++];
        }
    }

    static uint Sum(uint seed, byte[] data)
    {
        var (a, b) = (seed & 0xFFFF, seed >> 16);
        foreach (var x in data)
        {
            a = (a + x) % 0xFFF1;
            b = (b + a) % 0xFFF1;
        }
        return b << 16 | a;
    }
}
