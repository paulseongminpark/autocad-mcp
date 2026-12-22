using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace AutocadMcp.Engine.Ops;

static class Setup
{
    static object Modeled(Job job, Entity entity, string kind) => job.Create(entity, "", new { kind });

    [Op("write.entity.solid3d.primitive", "Test setup only", Writes = true)]
    static object Solid(Job job, string primitive = "box", double x = 1, double y = 1, double z = 1, double radius = 0.5, double height = 1, double topRadius = 0, double minorRadius = 0.2)
    {
        var solid = new Solid3d();
        solid.SetDatabaseDefaults(job.Db);
        if (primitive == "sphere") solid.CreateSphere(radius);
        else if (primitive == "torus") solid.CreateTorus(radius, minorRadius);
        else if (primitive == "wedge") solid.CreateWedge(x, y, z);
        else if (primitive == "pyramid") solid.CreatePyramid(height, 4, radius, topRadius);
        else if (primitive == "frustum") solid.CreateFrustum(height, radius, radius, topRadius);
        else solid.CreateBox(x, y, z);
        return Modeled(job, solid, "AcDb3dSolid");
    }

    [Op("modify.entity.solid3d.boolean", "Test setup only", Writes = true)]
    static object Boolean(Job job, string handle, string otherHandle, string boolOp = "unite")
    {
        var solid = job.Open<Solid3d>(handle, true);
        using var other = (Solid3d)job.Open<Solid3d>(otherHandle).Clone();
        solid.BooleanOperation(boolOp == "subtract" ? BooleanOperationType.BoolSubtract : boolOp == "intersect" ? BooleanOperationType.BoolIntersect : BooleanOperationType.BoolUnite, other);
        return new { modified = true, errorstatus = 0, handle, other_handle = otherHandle, bool_op = boolOp };
    }

    [Op("modify.entity.common", "Test setup only", Writes = true)]
    static object Modify(Job job, string handle, short setColorIndex)
    {
        job.Open<Entity>(handle, true).ColorIndex = setColorIndex;
        return new { modified = true, layer_set = false, color_set = true, linetype_set = false, handle };
    }

    static Polyline Rectangle(double width, double height)
    {
        var p = new Polyline();
        foreach (var (x, y) in new[] { (0.0, 0.0), (width, 0.0), (width, height), (0.0, height) })
            p.AddVertexAt(p.NumberOfVertices, new Point2d(x, y), 0, 0, 0);
        p.Closed = true;
        return p;
    }

    [Op("write.entity.surface", "Test setup only", Writes = true)]
    static object PlaneSurface(Job job, double width = 1, double height = 1)
    {
        using var profile = Rectangle(width, height);
        return Modeled(job, Autodesk.AutoCAD.DatabaseServices.Surface.CreateFrom(profile), "AcDbSurface");
    }

    [Op("write.entity.nurbsurface", "Test setup only", Writes = true)]
    static object Nurb(Job job, double width = 1, double height = 1)
    {
        var surface = new Autodesk.AutoCAD.DatabaseServices.NurbSurface();
        surface.SetDatabaseDefaults(job.Db);
        var knots = new KnotCollection { 0, 0, 1, 1 };
        surface.Set(1, 1, false, 2, 2, new Point3dCollection([new(0, 0, 0), new(width, 0, 0), new(0, height, 0), new(width, height, 0)]), new DoubleCollection([1, 1, 1, 1]), knots, knots);
        return Modeled(job, surface, "AcDbNurbSurface");
    }

    [Op("write.entity.subdmesh", "Test setup only", Writes = true)]
    static object Mesh(Job job)
    {
        var mesh = new SubDMesh();
        mesh.SetDatabaseDefaults(job.Db);
        mesh.Setbox(1, 1, 1, 1, 1, 1, 0);
        return Modeled(job, mesh, "AcDbSubDMesh");
    }

    [Op("write.entity.body", "Test setup only", Writes = true)]
    static object EmptyBody(Job job) => Modeled(job, new Body(), "AcDbBody");

    [Op("write.entity.region", "Test setup only", Writes = true)]
    static object Regions(Job job, string[] curves)
    {
        var segments = new DBObjectCollection();
        foreach (var handle in curves) segments.Add((DBObject)job.Open<Curve>(handle).Clone());
        var handles = Autodesk.AutoCAD.DatabaseServices.Region.CreateFromCurves(segments).Cast<Entity>().Select(r => job.Append(r).Handle.ToString()).ToArray();
        return new { created = true, region_count = handles.Length, handles, layer = "", modelspace_entities_after = job.ModelSpaceCount };
    }

    [Op("write.entity.circle", "Test setup only", Writes = true)]
    static object Ring(Job job, Point3d center, double radius = 1)
    {
        job.Append(new Circle(center, Vector3d.ZAxis, radius));
        return new { created = true, errorstatus = 0, layer = "", center, radius, modelspace_entities_after = job.ModelSpaceCount };
    }

    [Op("write.entity.xline", "Test setup only", Writes = true)]
    static object Infinite(Job job, Point3d @base, Vector3d? direction = null) => job.Create(new Xline { BasePoint = @base, UnitDir = direction ?? Vector3d.XAxis });

    [Op("write.entity.ray", "Test setup only", Writes = true)]
    static object HalfLine(Job job, Point3d @base, Vector3d? direction = null) => job.Create(new Ray { BasePoint = @base, UnitDir = direction ?? Vector3d.XAxis });

    [Op("write.entity.spline", "Test setup only", Writes = true)]
    static object Fit(Job job, Point3d[] points) => job.Create(new Spline(new Point3dCollection(points), 4, 0));
}
