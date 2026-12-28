using Autodesk.AutoCAD.Geometry;

namespace AutocadMcp.Engine;

readonly record struct Box(double Left, double Low, double Right, double High)
{
    public static Box Of(params IEnumerable<Point2d> points) => points.Aggregate(new Box(double.PositiveInfinity, double.PositiveInfinity, double.NegativeInfinity, double.NegativeInfinity),
        (box, p) => new(Math.Min(box.Left, p.X), Math.Min(box.Low, p.Y), Math.Max(box.Right, p.X), Math.Max(box.High, p.Y)));

    public static Box Of(Curve2d curve)
    {
        using var block = curve.OrthoBoundBlock;
        return Of(block.GetMinimumPoint(), block.GetMaximumPoint());
    }

    public static Box Of(Curve3d curve, Matrix3d plane)
    {
        using var block = curve.OrthoBoundBlock;
        var (low, high) = (block.GetMinimumPoint(), block.GetMaximumPoint());
        return Of(from x in new[] { low.X, high.X } from y in new[] { low.Y, high.Y } from z in new[] { low.Z, high.Z } select new Point3d(x, y, z).In(plane));
    }

    public bool Holds(Point2d p, double near) => p.X >= Left - near && p.X <= Right + near && p.Y >= Low - near && p.Y <= High + near;
}

sealed class Nearby
{
    readonly (int Index, Box Box)[] sorted;
    readonly double[] reach;

    public Nearby(IEnumerable<Box> boxes)
    {
        sorted = [.. boxes.Index().OrderBy(b => b.Item.Left)];
        reach = new double[sorted.Length];
        for (var i = 0; i < sorted.Length; i++) reach[i] = i == 0 ? sorted[i].Box.Right : Math.Max(reach[i - 1], sorted[i].Box.Right);
    }

    public IEnumerable<int> Around(Point2d point, double near)
    {
        var (first, end) = (0, sorted.Length);
        while (first < end)
        {
            var middle = (first + end) / 2;
            if (sorted[middle].Box.Left <= point.X + near) first = middle + 1;
            else end = middle;
        }
        for (var i = first - 1; i >= 0 && reach[i] >= point.X - near; i--)
            if (sorted[i].Box.Holds(point, near)) yield return sorted[i].Index;
    }
}

static class Planes
{
    public static Point2d In(this Point3d point, Matrix3d plane)
    {
        var p = point.TransformBy(plane);
        return new(p.X, p.Y);
    }

    public static double DistanceTo(this (Point2d Start, Point2d End) side, Point2d point)
    {
        var way = side.End - side.Start;
        var share = way.LengthSqrd == 0 ? 0 : Math.Clamp((point - side.Start).DotProduct(way) / way.LengthSqrd, 0, 1);
        return point.GetDistanceTo(side.Start + way * share);
    }

    public static double? MeetsAt(this (Point2d Start, Point2d End) line, (Point2d Start, Point2d End) side)
    {
        var (way, across, between) = (line.End - line.Start, side.End - side.Start, side.Start - line.Start);
        var turn = way.X * across.Y - way.Y * across.X;
        if (turn == 0) return null;
        var along = (between.X * way.Y - between.Y * way.X) / turn;
        return along is >= 0 and <= 1 ? (between.X * across.Y - between.Y * across.X) / turn : null;
    }

    public static bool Passes(this (Point2d Start, Point2d End) side, Point2d point) =>
        side.Start.Y > point.Y != side.End.Y > point.Y && point.X < side.Start.X + (side.End.X - side.Start.X) * (point.Y - side.Start.Y) / (side.End.Y - side.Start.Y);
}
