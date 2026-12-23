using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.GraphicsInterface;

namespace AutocadMcp.Engine.Ops;

sealed class OverruleStage : IDisposable
{
    readonly Job job;
    readonly Database before = HostApplicationServices.WorkingDatabase, db;
    readonly Stack<IDisposable> made = [];
    readonly ObjectId[] ids;

    public OverruleStage(Job job)
    {
        this.job = job;
        HostApplicationServices.WorkingDatabase = db = Keep(job.Empty()).Db;
        using var tr = db.TransactionManager.StartTransaction();
        var space = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForWrite);
        var box = new Solid3d();
        box.CreateBox(2, 2, 2);
        Entity[] actors = [new Line(new(-5, -5, 0), new(5, 5, 0)), new Circle(Point3d.Origin, Vector3d.ZAxis, 3), box, new AlignedDimension(new(0, 0, 0), new(4, 0, 0), new(2, 2, 0), "", db.Dimstyle)];
        foreach (var actor in actors)
        {
            actor.SetDatabaseDefaults(db);
            space.AppendEntity(actor);
            tr.AddNewlyCreatedDBObject(actor, true);
        }
        ids = [.. actors.Select(a => a.ObjectId)];
        tr.Commit();
    }

    T Keep<T>(T one) where T : IDisposable
    {
        made.Push(one);
        return one;
    }

    public void Play()
    {
        foreach (var id in ids)
            foreach (var act in Acts(id))
                try { act(); }
                catch (Autodesk.AutoCAD.Runtime.Exception) { }
    }

    IEnumerable<Action> Acts(ObjectId id)
    {
        yield return () => id.Open(OpenMode.ForRead).Dispose();
        yield return () => id.Open(OpenMode.ForWrite).Cancel();
        yield return () => { using var o = id.Open(OpenMode.ForWrite); o.Erase(); o.Erase(false); };
        yield return () => db.DeepCloneObjects([id], SymbolUtilityServices.GetBlockModelSpaceId(db), Keep(new IdMapping()), false);
        yield return () => Keep(job.CopyOf(db, [id]));
        using var other = new Circle(Point3d.Origin, Vector3d.ZAxis, 1);
        using var e = (Entity)id.Open(OpenMode.ForWrite);
        FullSubentityPath face = new([id], new(SubentityType.Face, 1));
        var points = new Point3dCollection();
        var grips = new GripDataCollection();
        yield return () => _ = e.ClassID;
        yield return () => _ = e.GeometricExtents;
        yield return () => e.IntersectWith(other, Intersect.OnBothOperands, points, 0, 0);
        yield return () => { using var draw = new WorldRecorder(db, RegenType.StandardDisplay, new()); e.WorldDraw(draw); };
        yield return () => { using var draw = new ViewportRecorder(db, RegenType.StandardDisplay, new()); e.ViewportDraw(draw); e.ViewportDrawLogicalFlags(draw); };
        yield return () => e.TransformBy(Matrix3d.Displacement(Vector3d.XAxis));
        yield return () => e.GetTransformedCopy(Matrix3d.Identity).Dispose();
        yield return () =>
        {
            using var parts = new DBObjectCollection();
            e.Explode(parts);
            foreach (DBObject part in parts) Keep(part);
        };
        yield return () => _ = e.CloneMeForDragging;
        yield return () => e.GetGripPoints(points, [], []);
        yield return () => e.GetGripPoints(grips, 1, 5, Vector3d.ZAxis, GetGripPointsFlags.GripPointsOnly);
        yield return () => e.MoveGripPointsAt([0], Vector3d.XAxis);
        yield return () => e.GetStretchPoints(points);
        yield return () => e.MoveStretchPointsAt([0], Vector3d.XAxis);
        yield return () => e.SetGripStatus(GripStatus.GripsDone);
        yield return () => e.GetObjectSnapPoints(ObjectSnapModes.ModeEnd, 0, Point3d.Origin, Point3d.Origin, Matrix3d.Identity, points, []);
        yield return () => e.IsContentSnappable();
        yield return () => _ = e.Visible;
        yield return () => e.Visible = true;
        yield return () => _ = e.CompoundObjectTransform;
        yield return () => e.GetSubentityGeometricExtents(face);
        yield return () => e.GetSubentity(face)?.Dispose();
        yield return () => e.GetSubentityPathsAtGraphicsMarker(SubentityType.Face, 0, Point3d.Origin, Matrix3d.Identity, []);
        yield return () => e.GetGraphicsMarkersAtSubentityPathIntPtr(face);
        yield return () => e.GetGripPointsAtSubentityPath(face, grips, 1, 5, Vector3d.ZAxis, GetGripPointsFlags.GripPointsOnly);
        yield return () => e.TransformSubentityPathsBy([face], Matrix3d.Displacement(Vector3d.ZAxis));
        yield return () => e.HighlightState(FullSubentityPath.Null);
        yield return () => e.PushHighlight(FullSubentityPath.Null, Autodesk.AutoCAD.GraphicsInterface.HighlightStyle.DashedAndThicken);
        yield return () => e.PopHighlight(FullSubentityPath.Null);
        yield return () => e.Highlight();
        yield return () => e.Unhighlight();
        if (e is not Dimension d) yield break;
        yield return () => d.DimensionStyle = d.DimensionStyle;
        yield return () => d.SetDimstyleData(Keep(d.GetDimstyleData()));
    }

    public void Dispose()
    {
        HostApplicationServices.WorkingDatabase = before;
        while (made.TryPop(out var one)) one.Dispose();
    }
}
