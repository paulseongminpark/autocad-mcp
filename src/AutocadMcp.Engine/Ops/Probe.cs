using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace AutocadMcp.Engine.Ops;

static class Probe
{
    [Op("write.entity.line", "Create a line", Writes = true)]
    static object Line(Job job, Point3d start, Point3d end, string layer = "") => job.Create(new Line(start, end), layer, new { start, end });

    [Op("write.entity.point", "Create a point", Writes = true)]
    static object Point(Job job, Point3d position, string layer = "") => job.Create(new DBPoint(position), layer);

    [Op("inspect.entity.common", "Common properties of one entity")]
    static object Common(Job job, string handle)
    {
        var e = job.Open<Entity>(handle);
        return Values.Common(e).With(new { lineweight = (int)e.LineWeight });
    }

    [Op("compute.geometry.point.distance", "Distance between two points")]
    static object Distance(Job job, Point3d a, Point3d b) => new { a, b, distance = a.DistanceTo(b) };
}
