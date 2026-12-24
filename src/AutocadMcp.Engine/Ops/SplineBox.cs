using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace AutocadMcp.Engine.Ops;

static class SplineBox
{
    const int Between = 8, Narrowings = 24;
    static readonly double Golden = (Math.Sqrt(5) - 1) / 2;

    public static Extents3d? Of(Spline x)
    {
        using var curve = x.GetGeCurve() as NurbCurve3d;
        if (curve is null) return null;
        var at = Stops(curve);
        var points = Array.ConvertAll(at, curve.EvaluatePoint);
        double[] low = [.. Enumerable.Range(0, 3).Select(axis => -Farthest(axis, -1))], high = [.. Enumerable.Range(0, 3).Select(axis => Farthest(axis, 1))];
        return new(new(low), new(high));

        double Farthest(int axis, int way)
        {
            var best = 0;
            for (var i = 1; i < points.Length; i++)
                if (way * points[i][axis] > way * points[best][axis]) best = i;
            var top = way * points[best][axis];
            if (Array.TrueForAll(points, p => p[axis] == points[best][axis])) return top;

            var (from, to) = (at[Math.Max(best - 1, 0)], at[Math.Min(best + 1, at.Length - 1)]);
            var (a, b) = (to - Golden * (to - from), from + Golden * (to - from));
            var (first, second) = (Value(a), Value(b));
            for (var i = 0; i < Narrowings; i++)
                if (first > second)
                {
                    (to, b, second) = (b, a, first);
                    a = to - Golden * (to - from);
                    first = Value(a);
                }
                else
                {
                    (from, a, first) = (a, b, second);
                    b = from + Golden * (to - from);
                    second = Value(b);
                }
            return Math.Max(top, Math.Max(first, second));

            double Value(double t) => way * curve.EvaluatePoint(t)[axis];
        }
    }

    static double[] Stops(NurbCurve3d curve)
    {
        var (from, to) = (curve.StartParameter, curve.EndParameter);
        double[] knots = [from, .. curve.Knots.Cast<double>().Where(k => k > from && k < to).Distinct().Order(), to];
        return [.. knots.Zip(knots.Skip(1)).SelectMany(span => Enumerable.Range(0, Between).Select(i => span.First + (span.Second - span.First) * i / Between)), to];
    }
}
