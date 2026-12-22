using System.ComponentModel;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace AutocadMcp.Engine.Ops;

static class Curves
{
    const string FlatPoints = "Each [x, y] or {x, y, bulge, start_width, end_width}. A z must be the same for every point and becomes the elevation";

    [Op("write.entity.line", "Create a line", Writes = true)]
    static object Line(Job job, Point3d start, Point3d end, string layer = "") => job.Create(new Line(start, end), layer, new { start, end });

    [Op("write.entity.circle", "Create a circle", Writes = true)]
    static object Circle(Job job, Point3d center, double radius = 1, string layer = "") =>
        job.Create(new Circle(center, Vector3d.ZAxis, radius), layer, new { center, radius });

    [Op("write.entity.arc", "Create a circular arc, counterclockwise from start_angle to end_angle", Writes = true)]
    static object Arc(Job job, Point3d center, double radius = 1, [Description("Radians")] double startAngle = 0, [Description("Radians")] double endAngle = Math.Tau, string layer = "") =>
        job.Create(new Arc(center, radius, startAngle, endAngle), layer);

    [Op("write.entity.ellipse", "Create an ellipse or an elliptical arc", Writes = true)]
    static object Ellipse(Job job, Point3d center, Vector3d? normal = null, [Description("From the center to the end of the long axis")] Vector3d? majorAxis = null,
        [Description("Short axis / long axis")] double radiusRatio = 1, double startAngle = 0, double endAngle = Math.Tau, string layer = "") =>
        job.Create(new Ellipse(center, normal ?? Vector3d.ZAxis, majorAxis ?? Vector3d.XAxis, radiusRatio, startAngle, endAngle), layer);

    [Op("write.entity.point", "Create a point", Writes = true)]
    static object Point(Job job, Point3d position, string layer = "") => job.Create(new DBPoint(position), layer);

    [Op("write.entity.ray", "Create a ray (starts at base, endless in direction)", Writes = true)]
    static object Ray(Job job, Point3d @base, Vector3d? direction = null, string layer = "") => job.Create(new Ray { BasePoint = @base, UnitDir = Unit(direction) }, layer);

    [Op("write.entity.xline", "Create a construction line (endless both ways through base)", Writes = true)]
    static object Xline(Job job, Point3d @base, Vector3d? direction = null, string layer = "") => job.Create(new Xline { BasePoint = @base, UnitDir = Unit(direction) }, layer);

    static Vector3d Unit(Vector3d? direction) => direction is not { } d ? Vector3d.XAxis : d.IsZeroLength() ? throw new OpError("INVALID_ARGUMENT", "direction must not be zero") : d.GetNormal();

    [Op("write.entity.spline", "Create a spline through fit points", Writes = true)]
    static object Spline(Job job, Point3d[] points, [Description("Degree + 1")] int order = 4, string layer = "")
    {
        AtLeast(2, points.Length);
        if (order < 2) throw new OpError("INVALID_ARGUMENT", "order must be 2 or more");
        return job.Create(new Spline(new Point3dCollection(points), order, 0), layer);
    }

    [Op("write.entity.polyline", "Create a lightweight polyline (LWPOLYLINE)", Writes = true)]
    static object Polyline(Job job, [Description(FlatPoints)] Vertex[] points, bool closed = false, string layer = "")
    {
        var line = new Polyline(points.Length) { Elevation = Elevation(points) };
        foreach (var (i, p) in points.Index()) line.AddVertexAt(i, p.Flat, p.Bulge, p.StartWidth, p.EndWidth);
        line.Closed = closed;
        return job.Create(line, layer);
    }

    [Op("write.entity.polyline2d", "Same as write.entity.polyline (LWPOLYLINE); write.entity.polyline2d.deep makes the old 2D POLYLINE", Writes = true)]
    static object SamePolyline(Job job, [Description(FlatPoints)] Vertex[] points, bool closed = false, string layer = "") => Polyline(job, points, closed, layer);

    [Op("write.entity.polyline2d.deep", "Create an old-style 2D POLYLINE with its own vertex objects", Writes = true)]
    static object Polyline2d(Job job, [Description(FlatPoints)] Vertex[] points, double? elevation = null, bool closed = false, double defaultStartWidth = 0, double defaultEndWidth = 0, string layer = "")
    {
        var height = Elevation(points, elevation);
        var line = new Polyline2d { Elevation = height, Closed = closed, DefaultStartWidth = defaultStartWidth, DefaultEndWidth = defaultEndWidth };
        return job.CreateWithParts(line, layer, points.Select(p => new Vertex2d(new(p.X, p.Y, height), p.Bulge, p.StartWidth, p.EndWidth, 0)), v => line.AppendVertex((Vertex2d)v));
    }

    [Op("write.entity.polyline3d", "Create a 3D polyline", Writes = true)]
    static object Polyline3d(Job job, Point3d[] points, bool closed = false, string layer = "")
    {
        AtLeast(2, points.Length);
        return job.Create(new Polyline3d(Poly3dType.SimplePoly, new Point3dCollection(points), closed), layer);
    }

    [Op("write.entity.mline", "Create a multiline in the drawing's current multiline style", Writes = true)]
    static object Mline(Job job, [Also("vertices")] Point3d[] points, bool closed = false, double scale = 1, string layer = "")
    {
        AtLeast(2, points.Length);
        if (scale == 0) throw new OpError("INVALID_ARGUMENT", "scale must not be 0");
        var line = new Mline();
        line.SetDatabaseDefaults(job.Db);
        Entities.Try("MLINE_BUILD_FAILED", () =>
        {
            line.Normal = Vector3d.ZAxis;
            line.Style = job.Db.CmlstyleID;
            line.Justification = MlineJustification.Top;
            line.Scale = scale;
            foreach (var p in points) line.AppendSegment(p);
            line.IsClosed = closed;
        });
        return job.Create(line, layer, new { vertex_count = line.NumberOfVertices });
    }

    static void AtLeast(int count, int given)
    {
        if (given < count) throw new OpError("MISSING_ARG", $"points needs at least {count} points");
    }

    static double Elevation(Vertex[] points, double? elevation = null)
    {
        AtLeast(2, points.Length);
        double[] heights = [.. points.Select(p => p.Z).Distinct()];
        if (heights is [0]) return elevation ?? 0;
        if (heights.Length == 1 && (elevation ?? heights[0]) == heights[0]) return heights[0];
        throw new OpError("INVALID_ARGUMENT", "a 2D polyline lies at one elevation: every z must be the same and agree with elevation");
    }
}
