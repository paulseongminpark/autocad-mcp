using System.ComponentModel;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using static AutocadMcp.Engine.Ops.Entities;

namespace AutocadMcp.Engine.Ops;

static class Areas
{
    [Op("write.entity.face", "Create a 3D face", Writes = true)]
    static object Face(Job job, Point3d p0, Point3d p1, Point3d p2, Point3d p3, string layer = "") => job.Create(new Face(p0, p1, p2, p3, true, true, true, true), layer);

    [Op("write.entity.solid2d", "Create a filled 2D SOLID; p2 and p3 are the corners across from p0 and p1", Writes = true)]
    static object Solid(Job job, Point3d p0, Point3d p1, Point3d p2, Point3d p3, string layer = "")
    {
        Level([p0.Z, p1.Z, p2.Z, p3.Z]);
        return job.Create(new Solid(p0, p1, p2, p3), layer);
    }

    [Op("write.entity.trace", "Create a TRACE", Writes = true)]
    static object Trace(Job job, Point3d p0, Point3d p1, Point3d p2, Point3d p3, string layer = "")
    {
        Level([p0.Z, p1.Z, p2.Z, p3.Z]);
        return job.Create(new Trace(p0, p1, p2, p3), layer);
    }

    [Op("write.entity.region", "Create regions from closed coplanar curves; the curves stay", Writes = true, Settles = true)]
    static object Region(Job job, [Description("Handles of the boundary curves")] string[] curves, string layer = "")
    {
        if (curves.Length == 0) throw new OpError("MISSING_ARG", "curves needs at least one handle");
        DBObject[] copies = [.. curves.Select(c => (DBObject)job.Open<Curve>(c, missing: "INVALID_INPUT").Clone())];
        DBObjectCollection regions;
        try { regions = Try("REGION_FAILED", () => Autodesk.AutoCAD.DatabaseServices.Region.CreateFromCurves([.. copies])); }
        finally { foreach (var copy in copies) copy.Dispose(); }
        if (regions.Count == 0) throw new OpError("REGION_FAILED", "the curves do not close");
        var handles = job.Place(regions, layer);
        return new { created = true, region_count = handles.Length, handles, layer, modelspace_entities_after = job.ModelSpaceCount };
    }

    [Op("write.entity.mpolygon", "Create a solid-filled MPOLYGON with one outer loop", Writes = true)]
    static object MPolygon(Job job, [Also("vertices")] Vertex[] points, string layer = "")
    {
        if (points.Length < 3) throw new OpError("MISSING_ARG", "points needs at least 3 points");
        if (points.Any(p => p.StartWidth != 0 || p.EndWidth != 0)) throw new OpError("INVALID_ARGUMENT", "an MPOLYGON has no widths");
        var elevation = Level(points.Select(p => p.Z));
        SystemObjects.DynamicLinker.LoadModule(Libraries.MPolygon, false, false);
        var polygon = new MPolygon();
        var made = job.Create(polygon, layer, new { kind = "AcDbMPolygon" });
        Try("MPOLYGON_BUILD_FAILED", () =>
        {
            polygon.Normal = Vector3d.ZAxis;
            polygon.Elevation = elevation;
            polygon.SetPattern(HatchPatternType.PreDefined, "SOLID");
            var loop = new MPolygonLoop();
            foreach (var p in points) loop.Add(new BulgeVertex(p.Flat, p.Bulge));
            if (points[^1].Flat != points[0].Flat) loop.Add(new BulgeVertex(points[0].Flat, 0));
            polygon.AppendMPolygonLoop(loop, true, 0);
            polygon.EvaluateHatch(false);
            polygon.BalanceDisplay();
        });
        return made;
    }
}
