using System.Runtime.InteropServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.DatabaseServices.Filters;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using AcadException = Autodesk.AutoCAD.Runtime.Exception;

namespace AutocadMcp.Engine.Ops;

public readonly record struct Reach(bool Known, Extents3d? Box, Extents3d? Shown)
{
    public static readonly Reach Nothing = new(true, null, null);

    public static Reach operator +(Reach a, Reach b) => new(a.Known && b.Known, Union(a.Box, b.Box), Union(a.Shown, b.Shown));

    static Extents3d? Union(Extents3d? a, Extents3d? b)
    {
        if (a is not { } all) return b;
        if (b is { } more) all.AddExtents(more);
        return all;
    }
}

public sealed unsafe class EntityExtents
{
    static readonly TimeSpan Longest = TimeSpan.FromMinutes(2);
    readonly Dictionary<ObjectId, Reach> blocks = [];
    readonly Dictionary<ObjectId, bool> frozen = [];

    public void Know(ObjectId block, Reach reach) => blocks[block] = reach;
    public Extents3d? Shown(ObjectId block) => blocks.GetValueOrDefault(block).Shown;

    public static Extents3d Exact(Entity e)
    {
        if (e is Spline or BlockReference && new EntityExtents().Of(e).Box is { } box) return box;
        LastFont.BecomeOurs();
        return e.GeometricExtents;
    }

    public Reach Of(Entity e, bool inBlock = false)
    {
        try
        {
            var reach = e is BlockReference insert ? Insert(insert) : Own(e);
            return Visible(e, inBlock) ? reach : reach with { Shown = null };
        }
        catch (AcadException) { return default; }
    }

    Reach Of(ObjectId id, bool inBlock)
    {
        using var e = id.Read<Entity>();
        return e is null ? default : Of(e, inBlock);
    }

    Reach Insert(BlockReference x)
    {
        var inside = Block(x.BlockTableRecord);
        var move = x.BlockTransform;
        var all = new Reach(inside.Known, Moved(inside.Box, move), Clipped(x, Moved(inside.Shown, move)));
        foreach (ObjectId id in x.AttributeCollection) all += Of(id, false);
        return x is MInsertBlock grid ? Repeated(all, grid) : all;
    }

    static Reach Repeated(Reach cell, MInsertBlock grid)
    {
        var turn = Matrix3d.PlaneToWorld(grid.Normal) * Matrix3d.Rotation(grid.Rotation, Vector3d.ZAxis, Point3d.Origin);
        var across = new Vector3d((grid.Columns - 1) * grid.ColumnSpacing, 0, 0).TransformBy(turn);
        var up = new Vector3d(0, (grid.Rows - 1) * grid.RowSpacing, 0).TransformBy(turn);
        return cell + At(across) + At(up) + At(across + up);

        Reach At(Vector3d to) => cell with { Box = Moved(cell.Box, Matrix3d.Displacement(to)), Shown = Moved(cell.Shown, Matrix3d.Displacement(to)) };
    }

    Reach Block(ObjectId id)
    {
        if (blocks.TryGetValue(id, out var known)) return known;
        blocks[id] = default;
        using var block = id.Read<BlockTableRecord>();
        if (block is null) return default;
        var all = Reach.Nothing;
        foreach (var member in block) all += Of(member, true);
        return blocks[id] = all;
    }

    static Reach Own(Entity e)
    {
        switch (e)
        {
            case Ray or Xline: return default;
            case AttributeReference { IsMTextAttribute: true, MTextAttribute: { } lines }: using (lines) return Measured(lines);
            case Ole2Frame: using (var loaded = (Entity)e.Clone()) return Measured(loaded);
            case Spline x: return SplineBox.Of(x) is { } box ? new(true, box, box) : Measured(e);
            case DBText x: return Drawn(e, !string.IsNullOrWhiteSpace(x.TextString));
            case MText x: return Drawn(e, !string.IsNullOrWhiteSpace(x.Text));
            case RasterImage x and not Wipeout: using (var source = x.ImageDefId.Read<RasterImageDef>()) return Drawn(e, source is not null);
            default: return Measured(e);
        }
    }

    static Reach Drawn(Entity e, bool something) => something ? Measured(e) : Measured(e) with { Shown = null };

    static Reach Measured(Entity e)
    {
        var at = stackalloc double[] { 1e20, 1e20, 1e20, -1e20, -1e20, -1e20 };
        if (e is not (Curve or Hatch)) LastFont.BecomeOurs();
        Deadline.In(Longest);
        var status = getGeomExtents(e.UnmanagedObject, at);
        Deadline.Lift();
        if (status is not (ErrorStatus.OK or ErrorStatus.NullExtents or ErrorStatus.InvalidExtents)) return default;
        if (status != ErrorStatus.OK || at[0] > at[3] || at[1] > at[4] || at[2] > at[5]) return Reach.Nothing;
        var box = new Extents3d(new(at[0], at[1], at[2]), new(at[3], at[4], at[5]));
        return new(true, box, box);
    }

    bool Visible(Entity e, bool inBlock) => e.Visible && (!Frozen(e.LayerId) || inBlock && e.LayerId == e.Database.LayerZero);

    bool Frozen(ObjectId id)
    {
        if (frozen.TryGetValue(id, out var known)) return known;
        using var layer = id.Read<LayerTableRecord>();
        return frozen[id] = layer?.IsFrozen == true;
    }

    static Extents3d? Moved(Extents3d? box, Matrix3d by)
    {
        if (box is not { } moved) return null;
        moved.TransformBy(by);
        return moved;
    }

    static Extents3d? Clipped(BlockReference x, Extents3d? shown)
    {
        if (shown is not { MinPoint: var low, MaxPoint: var high }) return null;
        using var extension = x.ExtensionDictionary.Read<DBDictionary>();
        using var filters = extension.Child<DBDictionary>("ACAD_FILTER");
        using var filter = filters.Child<SpatialFilter>("SPATIAL");
        if (filter is null || filter.Inverted || !filter.Definition.Enabled) return shown;
        using var block = x.BlockTableRecord.Read<BlockTableRecord>();
        if (block is { IsFromExternalReference: true, XrefStatus: not XrefStatus.Resolved }) return shown;
        var move = x.BlockTransform * filter.OriginalInverseBlockTransform;
        var window = new Extents3d();
        foreach (var p in filter.Definition.Ring()) window.AddPoint(new Point3d(p.X, p.Y, 0).TransformBy(move));
        low = new(Math.Max(low.X, window.MinPoint.X), Math.Max(low.Y, window.MinPoint.Y), low.Z);
        high = new(Math.Min(high.X, window.MaxPoint.X), Math.Min(high.Y, window.MaxPoint.Y), high.Z);
        return low.X <= high.X && low.Y <= high.Y ? new(low, high) : null;
    }

    [DllImport(Libraries.Acdb, EntryPoint = "?getGeomExtents@AcDbEntity@@UEBA?AW4ErrorStatus@Acad@@AEAVAcDbExtents@@@Z")] static extern ErrorStatus getGeomExtents(nint entity, double* box);
}
