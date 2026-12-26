namespace AutocadMcp.Ir;

sealed class Layouts
{
    readonly List<(byte[] Block, byte[] Name)> names = [];

    public Layouts(ReadOnlySpan<byte> layouts)
    {
        for (var each = new Parts(layouts); each.Next();)
            names.Add((each.Value.Member("block_table_record_handle"u8).ToArray(), each.Value.Member("name"u8).ToArray()));
    }

    public ReadOnlySpan<byte> Of(ReadOnlySpan<byte> owner)
    {
        foreach (var (block, name) in names)
            if (owner.SequenceEqual(block)) return name;
        return default;
    }
}

sealed record Row(int End, Fingerprint Identity, byte[] Handle);

sealed class Chunk(Layouts layouts, byte[] source, byte[] undecodedSource)
{
    readonly Sink geometry = new();
    readonly Sink rest = new();
    readonly Identity identity = new();
    bool whole;

    public Sink Text { get; } = new();
    public Sink References { get; } = new();
    public List<Row> Rows { get; } = [];
    public Dictionary<string, int> Types { get; } = [];
    public List<string> Unreadable { get; } = [];
    public int Undecoded { get; private set; }
    public bool OnPaper { get; private set; }

    public void Add(ReadOnlySpan<byte> raw)
    {
        var type = raw.Member("dxf_name"u8);
        var kind = type.SequenceEqual("\"AcDbTable\""u8) && raw.Member("cells"u8).IsEmpty
            ? Kind.UndecodedOf(type)
            : Kind.Of(type);
        var (inserted, pictured) = (kind.Is("block_reference"u8), kind.Is("rasterimage"u8) || kind.Is("wipeout"u8));
        ReadOnlySpan<byte> handle = "\"\""u8, layer = "\"\""u8, owner = "\"\""u8, space = "\"model\""u8, box = default, clip = default, block = default, effective = default;
        var evaluated = false;
        whole = true;
        rest.Cut(0);
        geometry.Cut(0);
        geometry.Add("{"u8).Member("kind"u8, kind.Name);

        for (var parts = new Parts(raw); parts.Next();)
        {
            var name = parts.Name;
            var value = parts.Value;
            if (!Field.Find(name, out var lift)) { geometry.Member(name, value); continue; }
            switch (lift)
            {
                case Lift.Skip: break;
                case Lift.Handle: handle = value; break;
                case Lift.Layer: layer = value; break;
                case Lift.Owner: owner = value; break;
                case Lift.Space: space = value; break;
                case Lift.Box: box = value; break;
                case Lift.Entity: if (!value.IsNothing) rest.Member(name, value); break;
                case Lift.EntityNumber: Numbers(rest, name, value); break;
                case Lift.Clip: clip = value; rest.Member(name, value); break;
                case Lift.Xdata: Xdata(value); break;
                case Lift.Origin:
                    Numbers(rest, name, value);
                    if (pictured) Numbers(geometry, name, value);
                    break;
                case Lift.BlockRecord:
                    if (!value.IsNothing) rest.Member(name, value);
                    if (inserted) geometry.Member(name, value);
                    break;
                case Lift.Raw: geometry.Member(name, value); break;
                case Lift.BlockName: block = value; geometry.Member(name, value); break;
                case Lift.Effective: effective = value; break;
                case Lift.Known: if (!value.IsNull) geometry.Member(name, value); break;
                case Lift.List: if (!value.IsNothing) geometry.Member(name, value); break;
                case Lift.NumberList: if (!value.IsNothing) Numbers(geometry, name, value); break;
                case Lift.Number: Numbers(geometry, name, value); break;
                case Lift.Numbers: geometry.Name(name).Floats(value); break;
                case Lift.Transform:
                    geometry.Name(name).Floats(value);
                    if (inserted && !value.IsNull) geometry.Name("transform"u8).Floats(value);
                    break;
                case Lift.Vertices: Vertices(value); break;
                case Lift.Instance: evaluated = Instance(value); break;
            }
        }
        if (inserted && (effective.IsEmpty && !evaluated ? block : effective) is { IsEmpty: false } named) geometry.Member("effective_name"u8, named);
        geometry.Add("}"u8);

        Text.Add("{"u8).Member("handle"u8, handle).Member("class"u8, type).Member("dxf_name"u8, kind.Dxf).Member("owner_handle"u8, owner).Member("space"u8, space);
        var layout = layouts.Of(owner);
        if (!layout.IsEmpty) Text.Member("layout"u8, layout);
        Text.Member("layer"u8, layer).Name("bbox"u8);
        if (box.IsEmpty) Extent.Write(geometry.Written, Text); else Text.Floats(box);
        Text.Member("geometry"u8, geometry.Written).Member("source"u8, kind.Decoded ? source : undecodedSource);
        if (rest.Length > 0) Text.Add(","u8).Add(rest.Written);
        Rows.Add(new(Text.Length, identity.Of(geometry.Written, kind.Name, kind.Dxf, type, space, layer), handle.ToArray()));

        if (inserted) Reference(handle, owner, space, layer, clip);
        Types[kind.Type] = Types.GetValueOrDefault(kind.Type) + 1;
        if (!kind.Decoded) Undecoded++;
        OnPaper |= space.SequenceEqual("\"paper\""u8);
        if (!whole) Unreadable.Add(handle.Text());
    }

    void Numbers(Sink to, ReadOnlySpan<byte> name, ReadOnlySpan<byte> value)
    {
        var start = to.Length;
        if (to.Name(name).Floats(value)) return;
        to.Cut(start);
        whole = false;
    }

    void Vertices(ReadOnlySpan<byte> value)
    {
        geometry.Name("vertices"u8).Add("["u8);
        for (var each = new Parts(value); each.Next();)
        {
            var start = geometry.Length;
            geometry.Item(default);
            var bare = each.Value[0] == '[';
            if (bare) geometry.Add("{\"point\":"u8);
            var read = geometry.Floats(each.Value);
            if (bare) geometry.Add("}"u8);
            if (read) continue;
            geometry.Cut(start);
            whole = false;
        }
        geometry.Add("]"u8);
    }

    bool Instance(ReadOnlySpan<byte> value)
    {
        var evaluated = false;
        geometry.Name("instance_semantics"u8).Add("{"u8);
        for (var parts = new Parts(value); parts.Next();)
        {
            geometry.Name(parts.Name);
            if (parts.Name.EndsWith("_spacing"u8)) geometry.Floats(parts.Value); else geometry.Add(parts.Value);
            evaluated |= parts.Name.SequenceEqual("dynamic_evaluated_btr_handle"u8) && !parts.Value.IsNull;
        }
        geometry.Add("}"u8);
        return evaluated;
    }

    void Xdata(ReadOnlySpan<byte> blocks)
    {
        if (blocks.IsNothing) return;
        rest.Name("xdata"u8).Add("["u8);
        for (var each = new Parts(blocks); each.Next();)
        {
            rest.Item("{"u8);
            for (var parts = new Parts(each.Value); parts.Next();) rest.Member(parts.Name.SequenceEqual("rows"u8) ? "items"u8 : parts.Name, parts.Value);
            rest.Add("}"u8);
        }
        rest.Add("]"u8);
    }

    void Reference(ReadOnlySpan<byte> handle, ReadOnlySpan<byte> owner, ReadOnlySpan<byte> space, ReadOnlySpan<byte> layer, ReadOnlySpan<byte> clip)
    {
        References.Add(References.Length == 0 ? "{"u8 : ",{"u8).Member("handle"u8, handle).Member("owner_handle"u8, owner).Member("space"u8, space).Member("layer"u8, layer);
        for (var parts = new Parts(geometry.Written); parts.Next();)
            if (parts.Name.SequenceEqual("position"u8)) References.Member("insertion_point"u8, parts.Value);
            else if (!parts.Name.SequenceEqual("kind"u8) && !parts.Name.SequenceEqual("transform"u8) && !parts.Name.SequenceEqual("effective_name"u8)) References.Member(parts.Name, parts.Value);
        if (!clip.IsEmpty) References.Member("xclip"u8, clip);
        References.Add("}"u8);
    }
}

static class Extent
{
    public static void Write(ReadOnlySpan<byte> geometry, Sink to)
    {
        Span<double> box = [double.MaxValue, double.MaxValue, double.MaxValue, double.MinValue, double.MinValue, double.MinValue];
        ReadOnlySpan<byte> center = default, radius = default;
        for (var parts = new Parts(geometry); parts.Next();)
            if (parts.Name.SequenceEqual("vertices"u8))
                for (var each = new Parts(parts.Value); each.Next();) Grow(each.Value.Member("point"u8), 0, box);
            else if (parts.Name.SequenceEqual("radius"u8)) radius = parts.Value;
            else if (parts.Name.SequenceEqual("center"u8)) Grow(center = parts.Value, 0, box);
            else if (parts.Name.SequenceEqual("start"u8) || parts.Name.SequenceEqual("end"u8) || parts.Name.SequenceEqual("position"u8)) Grow(parts.Value, 0, box);
        if (!center.IsEmpty && !radius.IsEmpty && radius.Number() is >= 0 and var reach) Grow(center, reach, box);

        to.Add("["u8);
        if (box[0] <= box[3])
            foreach (var value in box) to.Item(default).Float(value);
        to.Add("]"u8);
    }

    static void Grow(ReadOnlySpan<byte> point, double reach, Span<double> box)
    {
        var axis = 0;
        for (var each = new Parts(point); each.Next(); axis++)
        {
            var (at, spread) = (each.Value.Number(), axis < 2 ? reach : 0);
            box[axis] = Math.Min(box[axis], at - spread);
            box[axis + 3] = Math.Max(box[axis + 3], at + spread);
        }
    }
}
