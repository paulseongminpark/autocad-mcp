using System.ComponentModel;
using Autodesk.AutoCAD.Geometry;

namespace AutocadMcp.Engine.Ops;

static class GeometryCurves
{
    static CircularArc3d Circle(Point3d center, double radius) => new(center, Vector3d.ZAxis, radius);

    [Op("compute.geometry.lineseg", "Length and midpoint of a line segment")]
    static object Segment(Job job, Point3d a, Point3d b)
    {
        using var segment = new LineSegment3d(a, b);
        return new { start = a, end = b, length = a.DistanceTo(b), midpoint = segment.MidPoint };
    }

    [Op("compute.geometry.circarc", "Circle in the XY plane and its point at parameter 0")]
    static object CircArc(Job job, Point3d center, double radius = 1)
    {
        using var arc = Circle(center, radius);
        return new { center, radius = arc.Radius, point_at_param0 = arc.EvaluatePoint(0) };
    }

    [Op("compute.geometry.elliparc", "Radii of an ellipse in the XY plane")]
    static object Ellipse(Job job, Point3d center, double major = 2, double minor = 1)
    {
        using var ellipse = new EllipticalArc3d(center, Vector3d.XAxis, Vector3d.YAxis, major, minor);
        return new { center, major_radius = ellipse.MajorRadius, minor_radius = ellipse.MinorRadius, radius_ratio = major != 0 ? minor / major : 0 };
    }

    [Op("compute.geometry.curve.eval", "Point of a circle at a parameter (radians)")]
    static object Evaluate(Job job, Point3d center = default, double radius = 1, double param = 0)
    {
        using var arc = Circle(center, radius);
        return new { param, point = arc.EvaluatePoint(param), curve_kind = "circular_arc" };
    }

    [Op("compute.geometry.curve.sample", "Evenly spaced points on a circle")]
    static object Sample(Job job, Point3d center = default, double radius = 1, [Description("clamped to 2..1024")] int count = 8)
    {
        var requested = Math.Clamp(count, 2, 1024);
        using var arc = Circle(center, radius);
        var points = arc.GetSamplePoints(requested).Select(p => p.Point).ToArray();
        return new { requested, point_count = points.Length, points };
    }

    [Op("compute.geometry.curve.closest", "Closest point of a circle to a query point")]
    static object Closest(Job job, Point3d query, Point3d center = default, double radius = 1)
    {
        using var arc = Circle(center, radius);
        var closest = arc.GetClosestPointTo(query).Point;
        return new { query, closest_point = closest, distance = query.DistanceTo(closest) };
    }

    [Op("compute.geometry.curve.intersect", "Intersection points of two circles in parallel XY planes, centered at a and b")]
    static object Cross(Job job, Point3d a = default, Point3d b = default, double radiusA = 1, double radiusB = 1)
    {
        using var first = Circle(a, radiusA);
        using var second = Circle(b, radiusB);
        using var cross = new CurveCurveIntersector3d(first, second, new Vector3d(0, 0, 0));
        var points = Enumerable.Range(0, cross.NumberOfIntersectionPoints).Select(cross.GetIntersectionPoint).ToArray();
        return new { int_point_count = points.Length, points };
    }

    [Op("compute.geometry.nurbcurve", "Degree-1 NURBS through control points p0..p7 (a triangle when none are given)")]
    static object Nurb(Job job, Point3d? p0 = null, Point3d? p1 = null, Point3d? p2 = null, Point3d? p3 = null, Point3d? p4 = null, Point3d? p5 = null, Point3d? p6 = null, Point3d? p7 = null)
    {
        Point3d[] given = [.. new[] { p0, p1, p2, p3, p4, p5, p6, p7 }.OfType<Point3d>()];
        if (given.Length == 1) throw new OpError("INVALID_ARGUMENT", "at least 2 control points are needed");
        Point3d[] control = given.Length > 0 ? given : [new(0, 0, 0), new(1, 0, 0), new(1, 1, 0)];
        using var knots = new KnotCollection { 0 };
        for (var i = 0; i < control.Length; i++) knots.Add(i);
        knots.Add(control.Length - 1);
        using var curve = new NurbCurve3d(1, knots, new Point3dCollection(control), false);
        using var range = curve.GetInterval();
        return new { degree = 1, control_point_count = control.Length, start_point = curve.EvaluatePoint(range.LowerBound), curve_kind = "nurb_curve" };
    }

    [Op("compute.geometry.compositecurve", "Join segments a-b and b-c into one curve")]
    static object Composite(Job job, Point3d? a = null, Point3d? b = null, Point3d? c = null)
    {
        var middle = b ?? new Point3d(1, 0, 0);
        using var first = new LineSegment3d(a ?? Point3d.Origin, middle);
        using var second = new LineSegment3d(middle, c ?? new Point3d(1, 1, 0));
        using var curve = new CompositeCurve3d([first, second]);
        using var range = curve.GetInterval();
        return new { segment_count = 2, param_length = range.UpperBound - range.LowerBound, closed = curve.IsClosed() };
    }

    [Op("compute.geometry.surface.nurb", "Center point of a bilinear NURBS patch over the unit square")]
    static object Patch(Job job)
    {
        using var knots = new KnotCollection { 0, 0, 1, 1 };
        using var surface = new NurbSurface(1, 1, 2, 2, 2, 2, new Point3dCollection([new(0, 0, 0), new(1, 0, 0), new(0, 1, 0), new(1, 1, 0)]), new DoubleCollection([1, 1, 1, 1]), knots, knots);
        return new { u_degree = 1, v_degree = 1, control_point_count = 4, center_point = surface.EvaluatePoint(new Point2d(0.5, 0.5)) };
    }
}
