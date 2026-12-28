using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using AutocadMcp.Engine.Ops;

namespace AutocadMcp.Engine;

sealed class Heights
{
    static readonly Vector3d Slant = new(1, -1, 1);
    readonly Dictionary<ObjectId, Extents3d> atASlant = [];
    readonly HashSet<Database> looked = [];

    public static Extents3d Raised(Entity e, Extents3d fromAbove)
    {
        if (!ArchitecturalObjects.IsDrawn(e)) return fromAbove;
        using var sight = new Sight();
        return sight.LookAlong(Slant) && EntityExtents.Measured(e).Box is { } box ? Raised(fromAbove, box) : fromAbove;
    }

    public Reach Of(Entity e, Reach fromAbove)
    {
        if (fromAbove.Box is not { } flat || !ArchitecturalObjects.IsDrawn(e)) return fromAbove;
        if (looked.Add(e.Database)) LookAt(e.Database);
        if (!atASlant.TryGetValue(e.ObjectId, out var box)) return fromAbove;
        var raised = Raised(flat, box);
        return fromAbove with { Box = raised, Shown = raised };
    }

    void LookAt(Database db)
    {
        using var sight = new Sight();
        if (!sight.LookAlong(Slant)) return;
        foreach (var id in ArchitecturalObjects.In(db))
        {
            using var e = id.Read<Entity>();
            if (e is not null && EntityExtents.Measured(e).Box is { } box) atASlant[id] = box;
        }
    }

    static Extents3d Raised(Extents3d fromAbove, Extents3d atASlant)
    {
        var (low, high) = (fromAbove.MinPoint, fromAbove.MaxPoint);
        return new(new(low.X, low.Y, Math.Min(low.Z, atASlant.MinPoint.Z)), new(high.X, high.Y, Math.Max(high.Z, atASlant.MaxPoint.Z)));
    }
}
