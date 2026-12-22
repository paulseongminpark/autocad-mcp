using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace AutocadMcp.Engine.Ops;

static class Curves
{
    [Op("write.entity.arc", "Create a circular arc", Writes = true)]
    static object Arc(Job job, Point3d center, double radius = 1, double startAngle = 0, double endAngle = Math.Tau, string layer = "") =>
        job.Create(new Arc(center, radius, startAngle, endAngle), layer);

    [Op("write.entity.ellipse", "Create an ellipse", Writes = true)]
    static object Ellipse(Job job, Point3d center, Vector3d? normal = null, Vector3d? majorAxis = null, double radiusRatio = 1, double startAngle = 0, double endAngle = Math.Tau, string layer = "") =>
        job.Create(new Ellipse(center, normal ?? Vector3d.ZAxis, majorAxis ?? Vector3d.XAxis, radiusRatio, startAngle, endAngle), layer);

    [Op("write.entity.polyline3d", "Create a 3D polyline", Writes = true)]
    static object Polyline3d(Job job, Point3d[] points, string layer = "")
    {
        if (points.Length < 2) throw new OpError("MISSING_ARG", "points needs at least 2 points");
        return job.Create(new Polyline3d(Poly3dType.SimplePoly, new Point3dCollection(points), false), layer);
    }
}
