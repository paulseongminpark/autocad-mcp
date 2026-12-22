using System.ComponentModel;
using Autodesk.AutoCAD.Geometry;

namespace AutocadMcp.Engine.Ops;

static class GeometryKernel
{
    static double[][] Rows(Matrix3d m) => [.. Enumerable.Range(0, 4).Select(r => Enumerable.Range(0, 4).Select(c => m[r, c]).ToArray())];

    [Op("compute.geometry.point.distance", "Distance between two points")]
    static object Distance(Job job, Point3d a, Point3d b) => new { a, b, distance = a.DistanceTo(b) };

    [Op("compute.geometry.point.transform", "Translate a point")]
    static object Move(Job job, Point3d point, Vector3d translate = default) => new { input = point, translate, output = point + translate };

    [Op("compute.geometry.matrix.build", "Build a 4x4 translation or uniform scaling matrix")]
    static object Matrix(Job job, [Description("translate or scale")] string kind = "translate", [Description("only with kind=translate")] Vector3d? translate = null, [Description("only with kind=scale")] double? factor = null)
    {
        if (kind == "translate" && factor is null)
            return new { kind, translate = translate ?? default, matrix = Rows(Matrix3d.Displacement(translate ?? default)) };
        if (kind == "scale" && translate is null)
            return new { kind, factor = factor ?? 1, matrix = Rows(Matrix3d.Scaling(factor ?? 1, Point3d.Origin)) };
        throw new OpError("INVALID_ARGUMENT", "kind is translate (takes translate) or scale (takes factor)");
    }

    [Op("compute.geometry.matrix.compose", "Translate then scale about the origin, and invert the result")]
    static object Compose(Job job, Vector3d translate = default, double factor = 1)
    {
        var composed = Matrix3d.Displacement(translate).PreMultiplyBy(Matrix3d.Scaling(factor, Point3d.Origin));
        var invertible = double.IsFinite(1 / factor);
        var report = new Dictionary<string, object?> { ["composed"] = Rows(composed), ["invertible"] = invertible };
        if (invertible) report["inverse"] = Rows(Matrix3d.Scaling(1 / factor, Point3d.Origin).PreMultiplyBy(Matrix3d.Displacement(-translate)));
        return report;
    }

    [Op("compute.geometry.scale.build", "Build a 3D scale from one factor or from sx, sy, sz")]
    static object Scale(Job job, double? sx = null, double? sy = null, double? sz = null, double? factor = null)
    {
        var perAxis = sx is not null || sy is not null || sz is not null;
        if (perAxis && factor is not null) throw new OpError("INVALID_ARGUMENT", "give factor or sx, sy, sz, not both");
        var scale = factor is { } f ? new Scale3d(f) : new Scale3d(sx ?? 1, sy ?? 1, sz ?? 1);
        return new { sx = scale.X, sy = scale.Y, sz = scale.Z, proportional = scale.IsProportional() };
    }

    [Op("compute.geometry.tolerance", "Default geometric tolerances")]
    static object Tolerances(Job job) => new { equal_point = Tolerance.Global.EqualPoint, equal_vector = Tolerance.Global.EqualVector };
}
