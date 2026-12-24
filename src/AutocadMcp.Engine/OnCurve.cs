using Autodesk.AutoCAD.Geometry;

namespace AutocadMcp.Engine;

#pragma warning disable RS0030
static class OnCurve
{
    public static (double Parameter, Point3d Point) Nearest(this Curve3d curve, Point3d point)
    {
        using var on = curve.GetClosestPointTo(point);
        return (on.Parameter, on.Point);
    }

    public static (double Parameter, Point3d Point) Nearest(this Curve3d curve, Point3d point, Vector3d along)
    {
        using var on = curve.GetProjectedClosestPointTo(point, along);
        return (on.Parameter, on.Point);
    }

    public static (double Parameter, Point2d Point) Nearest(this Curve2d curve, Point2d point)
    {
        using var on = curve.GetClosestPointTo(point);
        return (on.Parameter, on.Point);
    }

    public static Point3d[] Spread(this Curve3d curve, int count) => [.. curve.GetSamplePoints(count).Select(on => { using (on) return on.Point; })];

    public static Vector3d Way(this Curve3d curve, double parameter) => PointOnCurve3d.GetDerivative(1, curve, parameter);
}
#pragma warning restore RS0030
