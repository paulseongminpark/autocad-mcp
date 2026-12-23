using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using AutocadMcp.Engine.Ops;

namespace AutocadMcp.Engine;

sealed record Boundary(Point3d[][] Loops, ObjectId[][] Sources, bool[] Outer, Vector3d Normal, double Size)
{
    public double Near => Close * Size;

    const double Close = 1e-6;

    public static Boundary? Of(ObjectId id)
    {
        using var hatch = id.Read<Hatch>();
        return Of(hatch);
    }

    public static Boundary? Of(Hatch? hatch)
    {
        if (HatchTies.Sources(hatch) is not { } tied) return null;
        var outer = Enumerable.Range(0, tied.Length).Select(i => hatch!.LoopTypeAt(i).HasFlag(HatchLoopTypes.External)).ToArray();
        return new([.. Enumerable.Range(0, tied.Length).Select(i => Along(hatch!, i, 2).ToArray())], tied, outer.Contains(true) ? outer : [.. outer.Select(_ => true)], hatch!.Normal, HatchTies.Size(hatch));
    }

    public static bool LiesBetween(ObjectId[] sources, double near)
    {
        if (sources.Length < 2) return false;
        var figures = sources.Select(Figure.Of).ToArray();
        if (figures.Any(f => f is not { Pieces.Length: > 0 })) return true;
        var rest = figures.Select(f => (Start: f!.Pieces[0].StartPoint, End: f.Pieces[^1].EndPoint)).ToList();
        var (start, at) = rest[0];
        rest.RemoveAt(0);
        while (rest.FindIndex(r => r.Start.DistanceTo(at) <= near || r.End.DistanceTo(at) <= near) is >= 0 and var next)
        {
            at = rest[next].Start.DistanceTo(at) <= near ? rest[next].End : rest[next].Start;
            rest.RemoveAt(next);
        }
        return rest.Count > 0 || at.DistanceTo(start) > near;
    }

    public static bool RunsAlong(ObjectId id, ObjectId[][] sources)
    {
        using var hatch = id.Read<Hatch>()!;
        var (normal, near) = (hatch.Normal, Tolerance(hatch));
        return sources.Index().Where(loop => loop.Item.Length > 0).All(loop =>
        {
            var figures = loop.Item.Select(Figure.Of).ToArray();
            return Along(hatch, loop.Index, 8).All(p => figures.Any(f => f?.Carries(p, normal, near) == true));
        });
    }

    public bool HasTheSourcesOf(Boundary was) => Sources.SelectMany(ids => ids).ToHashSet().SetEquals(was.Sources.SelectMany(ids => ids));

    public bool IsWhere(Boundary was) => Loops.SelectMany(l => l).SequenceEqual(was.Loops.SelectMany(l => l));

    public bool MovedAsOneSince(Boundary was, Func<ObjectId, (Figure? Was, Figure? Now)> source, ICollection<ObjectId> changed)
    {
        if (!Loops.Select(l => l.Length).SequenceEqual(was.Loops.Select(l => l.Length))) return false;
        var pairs = was.Loops.SelectMany(l => l).Zip(Loops.SelectMany(l => l)).ToList();
        if (pairs.Count == 0) return false;
        foreach (var id in Sources.SelectMany(ids => ids).Distinct())
            if (source(id) is ({ } old, { } now) && old.Rest == now.Rest && old.Marks.Length == now.Marks.Length) pairs.AddRange(old.Marks.Zip(now.Marks));
            else if (changed.Contains(id)) return false;
        var first = pairs[0];
        var far = pairs.MaxBy(p => p.First.DistanceTo(first.First));
        var size = far.First.DistanceTo(first.First);
        if (size == 0) return false;
        var line = new Line3d(first.First, far.First);
        var aside = pairs.MaxBy(p => line.GetDistanceTo(p.First));
        var grown = far.Second.DistanceTo(first.Second) / size;
        var near = 1e-9 * size * grown + 1e-12 * pairs.Max(p => p.Second.DistanceTo(Point3d.Origin));
        return grown > 0 && pairs.All(p => Kept(p, first) && Kept(p, far) && Kept(p, aside));

        bool Kept((Point3d First, Point3d Second) p, (Point3d First, Point3d Second) mark) => Math.Abs(p.Second.DistanceTo(mark.Second) - grown * p.First.DistanceTo(mark.First)) <= near;
    }

    public static double Tolerance(Hatch hatch) => Close * HatchTies.Size(hatch);

    public static Curve3d[] Outline(Hatch hatch) => [.. Enumerable.Range(0, hatch.NumberOfLoops).SelectMany(i => Outline(hatch, i))];

    public static Curve3d[] Outline(Hatch hatch, int index) =>
        [.. from edge in Edges(hatch, index)
            let points = Along(hatch, edge, edge is LineSegment2d ? 1 : 16).ToArray()
            from side in points.Zip(points.Skip(1))
            where side.First != side.Second
            select new LineSegment3d(side.First, side.Second)];

    static IEnumerable<Point3d> Along(Hatch hatch, int index, int parts) => Edges(hatch, index).SelectMany(edge => Along(hatch, edge, parts));

    static IEnumerable<Point3d> Along(Hatch hatch, Curve2d edge, int parts)
    {
        var world = Matrix3d.PlaneToWorld(hatch.Normal);
        var span = edge.GetInterval();
        for (var i = 0; i <= parts; i++)
        {
            var p = edge.EvaluatePoint(span.LowerBound + (span.UpperBound - span.LowerBound) * i / parts);
            yield return new Point3d(p.X, p.Y, hatch.Elevation).TransformBy(world);
        }
    }

    public static IEnumerable<Curve2d> Edges(Hatch hatch, int index)
    {
        var loop = hatch.GetLoopAt(index);
        using var curves = loop.Curves;
        if (!loop.IsPolyline) return [.. curves.Cast<Curve2d>().Select(curve => (Curve2d)curve.Clone())];
        var corners = loop.Polyline.Cast<BulgeVertex>().ToList();
        if (corners.Count > 1 && corners[0].Vertex != corners[^1].Vertex) corners.Add(corners[0]);
        return corners.Zip(corners.Skip(1), (a, b) => a.Bulge == 0 ? (Curve2d)new LineSegment2d(a.Vertex, b.Vertex) : new CircularArc2d(a.Vertex, b.Vertex, a.Bulge, false));
    }
}
