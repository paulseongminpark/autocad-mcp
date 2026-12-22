using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace AutocadMcp.Engine.Ops;

static class EntityRead
{
    [Op("inspect.entity.common", "Layer, color, linetype, lineweight and visibility of one entity")]
    static object Common(Job job, string handle)
    {
        var entity = job.Find<Entity>(handle);
        return Values.Common(entity).With(new { lineweight = (int)entity.LineWeight });
    }

    [Op("inspect.entity.geomextents", "World-space bounding box of one entity")]
    static object Extents(Job job, string handle)
    {
        var entity = job.Find<Entity>(handle);
        var common = Values.Common(entity);
        var (box, status) = Reading.Get(() => EntityExtents.Exact(entity));
        return status == 0 ? common.With(new { min = box.MinPoint, max = box.MaxPoint, has_extents = true }) : common.With(new { extents_status = status, has_extents = false });
    }

    [Op("inspect.entity.osnap", "Endpoint object-snap points of one entity")]
    static object Osnap(Job job, string handle)
    {
        var entity = job.Find<Entity>(handle);
        var points = new Point3dCollection();
        var status = Reading.Status(() => entity.GetObjectSnapPoints(ObjectSnapModes.ModeEnd, 0, Point3d.Origin, Point3d.Origin, Matrix3d.Identity, points, new IntegerCollection()));
        return new { snap_mode = "end", point_count = points.Count, points = points.Cast<Point3d>(), osnap_status = status };
    }

    [Op("inspect.curve.protocol", "Start, end, closed, planar and area of a curve")]
    static object CurveProtocol(Job job, string handle)
    {
        if (job.Find<Entity>(handle) is not Curve curve) return new { is_curve = false };
        var report = new Dictionary<string, object?> { ["is_curve"] = true };
        Add("start", () => curve.StartPoint);
        Add("end", () => curve.EndPoint);
        report["closed"] = curve.Closed;
        report["planar"] = curve.IsPlanar;
        if (curve.Closed) Add("area", () => curve.Area);
        return report;

        void Add<T>(string key, Func<T> read)
        {
            var (value, status) = Reading.Get(read);
            if (status == 0) report[key] = value;
        }
    }

    [Op("compute.entity.intersect", "Intersection points of two entities")]
    static object Intersections(Job job, string handleA, string handleB)
    {
        var first = job.Open<Entity>(handleA);
        var second = job.Open<Entity>(handleB);
        var points = new Point3dCollection();
        var status = Reading.Status(() => first.IntersectWith(second, Intersect.OnBothOperands, points, IntPtr.Zero, IntPtr.Zero));
        return new { intersect_status = status, point_count = points.Count, points = points.Cast<Point3d>() };
    }

    [Op("compute.solid3d.interference", "Whether two 3D solids overlap")]
    static object Interference(Job job, string handleA, string handleB)
    {
        var first = job.Open<Solid3d>(handleA, missing: "WRONG_OBJECT_TYPE");
        var second = job.Open<Solid3d>(handleB, missing: "WRONG_OBJECT_TYPE");
        var (interfere, status) = Reading.Get(() => first.CheckInterference(second));
        return new { check_status = status, solids_interfere = interfere };
    }
}
