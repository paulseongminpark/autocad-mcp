using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using AcadException = Autodesk.AutoCAD.Runtime.Exception;

namespace AutocadMcp.Engine.Ops;

sealed record LineageStep(string SourceDefHandle, string InsertEntityHandle, string TargetDefHandle, int ArrayRowIndex = 0, int ArrayColIndex = 0);

sealed record ShownSegment(string Definition, string Entity, LineageStep[] Lineage, WorldClip[] Clips, int Ordinal, Flat World);

sealed class LayerTally
{
    public List<ShownSegment> Shown { get; } = [];
    public HashSet<ObjectId> Unsupported { get; } = [];
    public int Entities { get; set; }
    public int Expected { get; set; }
    public int Curved { get; set; }
    public int Points { get; set; }
}

static class DisplayReading
{
    public static T Need<T>(this ObjectId id, string code) where T : DBObject
    {
        try
        {
            var found = id.Open(OpenMode.ForRead);
            if (found is T wanted) return wanted;
            found.Dispose();
        }
        catch (AcadException e) { throw new OpError(code, $"could not open {id.Handle}: {e.ErrorStatus}"); }
        throw new OpError(code, $"{id.Handle} is not a {typeof(T).Name}");
    }
}

sealed class DisplayWalk(Database db, ObjectId[] targets, bool linear)
{
    readonly record struct Member(ObjectId Id, string Handle, ObjectId Layer, ObjectId Block);
    readonly record struct Piece(int Ordinal, Point3d From, Point3d To);
    sealed record Shape(bool Visible, List<Piece> Pieces, int Curved, int Points, bool Unsupported);
    sealed record Insert(bool Visible, Matrix3d Transform, BlockClip? Clip);
    sealed record Place(Matrix3d World, ObjectId Layer, bool Drawn, LineageStep[] Lineage, WorldClip[] Clips);

    readonly Dictionary<ObjectId, Member[]> members = [];
    readonly Dictionary<ObjectId, bool?> reached = [];
    readonly Dictionary<ObjectId, Shape> shapes = [];
    readonly Dictionary<ObjectId, Insert> inserts = [];
    readonly Dictionary<ObjectId, (bool Frozen, bool Off, bool Xref)> layers = [];

    public ObjectId Root { get; } = SymbolUtilityServices.GetBlockModelSpaceId(db);
    public Dictionary<ObjectId, LayerTally> Tallies { get; } = targets.ToDictionary(id => id, _ => new LayerTally());
    public SortedSet<string> Missing { get; } = new(StringComparer.Ordinal);

    public void Run()
    {
        var found = Reaches(Root);
        if (Missing.Count > 0 && targets.Any(id => id == db.LayerZero || State(id).Xref))
            throw new OpError("XREF_UNRESOLVED", $"the target layers can hold lines of drawings that were not found: {string.Join(", ", Missing)}");
        if (found) Visit(Root, new(Matrix3d.Identity, ObjectId.Null, true, [], []));
    }

    static T Known<T>(Dictionary<ObjectId, T> kept, ObjectId id, Func<ObjectId, T> read) => kept.TryGetValue(id, out var known) ? known : kept[id] = read(id);

    bool Reaches(ObjectId block)
    {
        if (reached.TryGetValue(block, out var known)) return known ?? throw new OpError("BLOCK_GRAPH_CYCLE", $"block {block.Handle} contains itself");
        reached[block] = null;
        var found = false;
        foreach (var member in Known(members, block, Members))
            if (!member.Block.IsNull) found |= Reaches(member.Block);
            else if (Tallies.TryGetValue(member.Layer, out var tally))
            {
                tally.Entities++;
                found = true;
            }
        reached[block] = found;
        return found;
    }

    Member[] Members(ObjectId block)
    {
        using var record = block.Need<BlockTableRecord>("BLOCK_DEFINITION_OPEN_FAILED");
        if (record.IsFromExternalReference && record.XrefStatus is not (XrefStatus.Resolved or XrefStatus.Unloaded)) Missing.Add(record.Name);
        return [.. record.Cast<ObjectId>().Select(Read).Where(m => m.Layer.IsValid).OrderBy(m => m.Handle, StringComparer.Ordinal)];

        static Member Read(ObjectId id)
        {
            using var entity = id.Need<Entity>("ENTITY_OPEN_FAILED");
            return entity is not BlockReference insert ? new(id, id.Handle.ToString(), entity.LayerId.ConvertToRedirectedId(), ObjectId.Null)
                : insert.BlockTableRecord.IsNull ? default : new(id, id.Handle.ToString(), insert.LayerId.ConvertToRedirectedId(), insert.BlockTableRecord);
        }
    }

    void Visit(ObjectId block, Place at)
    {
        foreach (var member in members[block])
            if (member.Block.IsNull)
            {
                if (Tallies.TryGetValue(member.Layer, out var tally)) Show(block, member, tally, at);
            }
            else if (Reaches(member.Block)) Visit(member.Block, Enter(block, member, at));
    }

    Place Enter(ObjectId block, Member member, Place at)
    {
        var insert = Known(inserts, member.Id, ReadInsert);
        var world = at.World * insert.Transform;
        var layer = Effective(member, at);
        return new(world, layer, at.Drawn && insert.Visible && !State(layer).Frozen,
            [.. at.Lineage, new(block.Handle.ToString(), member.Handle, member.Block.Handle.ToString())],
            insert.Clip is { } clip ? [.. at.Clips, clip.In(world)] : at.Clips);
    }

    static Insert ReadInsert(ObjectId id)
    {
        using var insert = id.Need<BlockReference>("ENTITY_OPEN_FAILED");
        if (insert is MInsertBlock grid && (grid.Rows != 1 || grid.Columns != 1))
            throw new OpError("TARGET_ARRAY_INSERT_UNSUPPORTED", $"insert {id.Handle} is an array of {grid.Rows} rows and {grid.Columns} columns; only single inserts are supported on the way to a target layer");
        return new(insert.Visible, insert.BlockTransform, BlockClip.Of(insert));
    }

    ObjectId Effective(Member member, Place at) => member.Layer == db.LayerZero && !at.Layer.IsNull ? at.Layer : member.Layer;

    (bool Frozen, bool Off, bool Xref) State(ObjectId layer) => Known(layers, layer, id =>
    {
        using var record = id.Need<LayerTableRecord>("LAYER_STATE_UNRESOLVED");
        return (record.IsFrozen, record.IsOff, record.IsDependent);
    });

    void Show(ObjectId block, Member member, LayerTally tally, Place at)
    {
        var shape = Known(shapes, member.Id, ReadShape);
        tally.Curved += shape.Curved;
        tally.Points += shape.Points;
        if (shape.Unsupported) tally.Unsupported.Add(member.Id);
        var drawn = at.Drawn && shape.Visible && State(Effective(member, at)) is { Frozen: false, Off: false };
        foreach (var piece in shape.Pieces)
        {
            var world = Plan(piece.From.TransformBy(at.World), piece.To.TransformBy(at.World));
            if (world.IsPoint)
            {
                if (!linear) throw new OpError("DEGENERATE_WORLD_TARGET", $"segment {piece.Ordinal} of {member.Handle} is a point in plan");
                tally.Points++;
                continue;
            }
            tally.Expected++;
            Flat[] left = drawn ? [world] : [];
            foreach (var clip in at.Clips) left = [.. left.SelectMany(clip.Keep)];
            if (left.Length > 1) throw new OpError("SPLIT_TARGET_SEGMENT_UNSUPPORTED", $"a clip cuts segment {piece.Ordinal} of {member.Handle} into {left.Length} pieces");
            if (left is [var seen]) tally.Shown.Add(new(block.Handle.ToString(), member.Handle, at.Lineage, at.Clips, piece.Ordinal, seen));
        }
    }

    Shape ReadShape(ObjectId id)
    {
        using var entity = id.Need<Entity>("ENTITY_OPEN_FAILED");
        var pieces = new List<Piece>();
        var (curved, points) = (0, 0);
        switch (entity)
        {
            case Line line:
                Add(0, line.StartPoint, line.EndPoint, "DEGENERATE_TARGET_LINE");
                break;
            case Polyline line:
                var count = line.NumberOfVertices;
                if (count < 2 && !linear) throw new OpError("DEGENERATE_TARGET_POLYLINE", $"{id.Handle} has fewer than two vertices");
                var segments = Enumerable.Range(0, line.Closed ? count : Math.Max(0, count - 1)).Where(i => count != 2 || i == 0 || Bends(line, i)).ToArray();
                if (!linear && segments.Any(i => Bends(line, i))) throw new OpError("TARGET_BULGE_UNSUPPORTED", $"{id.Handle} has curved segments");
                foreach (var i in segments)
                {
                    var (from, to) = (line.GetPoint3dAt(i), line.GetPoint3dAt((i + 1) % count));
                    if (Bends(line, i) && !Plan(from, to).IsPoint) curved++;
                    else Add(i, from, to, "DEGENERATE_TARGET_POLYLINE");
                }
                break;
            default:
                if (!linear) throw new OpError("TARGET_ENTITY_TYPE_UNSUPPORTED", $"{id.Handle} is {entity.GetRXClass().DxfName}; only LINE and LWPOLYLINE are straight segments");
                return new(entity.Visible, [], 0, 0, true);
        }
        return new(entity.Visible, pieces, curved, points, false);

        void Add(int ordinal, Point3d from, Point3d to, string code)
        {
            if (from.DistanceTo(to) > Flat.Near) pieces.Add(new(ordinal, from, to));
            else if (linear) points++;
            else throw new OpError(code, $"segment {ordinal} of {id.Handle} has no length");
        }
    }

    static bool Bends(Polyline line, int i) => Math.Abs(line.GetBulgeAt(i)) > Flat.Near;

    static Flat Plan(Point3d from, Point3d to) => new(new(from.X, from.Y), new(to.X, to.Y));
}
