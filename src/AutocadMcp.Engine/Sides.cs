using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace AutocadMcp.Engine;

sealed class Sides(Boundary was, Func<ObjectId, (Figure? Was, Figure? Now)> source)
{
    sealed record Face(Point3d Was, bool Changed, Curve3d Piece, Point3d Point, Vector3d Inward);
    sealed record Side(Point2d Was, bool Known, List<Point2d> Places, List<(Point2d Start, Point2d End)> Straights);

    const int Tried = 12, Choices = 3, Sway = 3, Off = 10;

    readonly Dictionary<ObjectId, (Figure? Was, Figure? Now)> figures = was.Sources.SelectMany(ids => ids).Distinct().ToDictionary(id => id, source);
    readonly Matrix3d plane = Matrix3d.WorldToPlane(was.Normal);
    Side[][]? loops;
    double? open;

    public static Point2d[] InsideOf(Hatch hatch)
    {
        if (Boundary.Of(hatch) is not { } now) return [];
        var outline = new Figure(Boundary.Outline(hatch), []);
        return new Sides(now with { Sources = [.. now.Loops.Select(_ => new[] { hatch.ObjectId })] }, _ => (outline, outline)).Insides() is [var points, ..] ? points : [];
    }

    Side[][] Loops => loops ??= [.. was.Loops.Select((points, i) => points.Chunk(3).Select(side => Now(side[1], was.Sources[i])).ToArray())];

    public bool KeptBy(Hatch hatch) =>
        hatch.NumberOfLoops == Loops.Length && Loops.Index().All(loop =>
        {
            var edges = Boundary.Edges(hatch, loop.Index).ToArray();
            var nearby = new Nearby(edges.Select(Box.Of));
            var straights = edges.OfType<LineSegment2d>().Where(e => e.Length > was.Near).Select(e => (e.StartPoint, e.EndPoint)).ToArray();
            return loop.Item.Where(side => side.Known).All(side => side.Places.Any(p => nearby.Around(p, was.Near).Any(i => edges[i].GetDistanceTo(p) <= was.Near))
                || side.Straights.Any(s => straights.Any(e => s.DistanceTo(e.StartPoint) <= was.Near && s.DistanceTo(e.EndPoint) <= was.Near)));
        });

    public bool Stays(Hatch before, Hatch now)
    {
        var sides = Loops.SelectMany(loop => loop).ToArray();
        if (figures.Values.Any(figure => figure.Now is null) || sides.Any(side => side.Known && side.Places.Count == 0)) return true;
        var reach = Sway * sides.SelectMany(side => side.Places.Select(side.Was.GetDistanceTo)).DefaultIfEmpty().Max() + was.Size / Sight.Pixels;
        var old = Edges(before).ToArray();
        var nearby = new Nearby(old.Select(Box.Of));
        var rings = new Lazy<(Point2d Start, Point2d End)[][]>(() => [.. Enumerable.Range(0, before.NumberOfLoops).Select(i => Boundary.Outline(before, i).Select(side => (side.StartPoint.In(plane), side.EndPoint.In(plane))).ToArray())]);
        return Edges(now).Select(Middle).All(p => nearby.Around(p, reach).Any(i => old[i].GetDistanceTo(p) <= reach) || rings.Value.Any(ring => ring.Count(side => side.Passes(p)) % 2 == 1));

        static Point2d Middle(Curve2d edge)
        {
            var span = edge.GetInterval();
            return edge.EvaluatePoint((span.LowerBound + span.UpperBound) / 2);
        }
    }

    static IEnumerable<Curve2d> Edges(Hatch hatch) => Enumerable.Range(0, hatch.NumberOfLoops).SelectMany(i => Boundary.Edges(hatch, i));

    public bool OpensNoGap(Hatch before, Hatch now) =>
        Gap(now, HatchTies.Sources(now)!, id => figures.TryGetValue(id, out var known) ? known.Now : Figure.Of(id)) <= Math.Max(open ??= Gap(before, was.Sources, id => figures[id].Was), was.Size / Sight.Pixels);

    public IEnumerable<ObjectId[]> Idle(Hatch before)
    {
        var lines = figures.Where(f => f.Value is ({ Pieces.Length: > 0 }, null or { Pieces.Length: > 0 })).OrderBy(f => f.Value.Now?.Pieces.Sum(piece => Figure.At(piece, 0).DistanceTo(Figure.At(piece, .5)))).Select(f => f.Key).ToArray();
        var parts = was.Sources.Index().SelectMany(loop => Bearers([.. Boundary.Edges(before, loop.Index)], [.. loop.Item.Where(lines.Contains)])).ToArray();
        return IdleSources.Choices(lines, parts, (id, place) => figures[id].Now!.Carries(place, was.Normal, was.Near), id => figures[id].Now is null);
    }

    IEnumerable<Bearer[]> Bearers(Curve2d[] edges, ObjectId[] sources)
    {
        var pieces = sources.SelectMany(id => figures[id].Was!.Pieces.Select((piece, i) => (Source: id, Piece: piece, Now: figures[id] is var (old, now) && now?.Pieces.Length == old!.Pieces.Length ? now.Pieces[i] : null))).ToArray();
        var whole = new Figure([.. pieces.Select(piece => piece.Piece)], []);
        return from part in Parts(edges, whole)
               let bearers = whole.At(part.Middle, was.Normal, was.Near).Select(at => new Bearer(pieces[at.Piece].Source, pieces[at.Piece].Now is { } now ? Figure.At(now, at.Share) : null)).ToArray()
               where bearers.Length > 0
               select bearers;
    }

    public bool AreWholeWithout(ObjectId[] left, Hatch now) => left.Length == 0 || FaceAsBefore(now) && !Partition.Divides(now, [.. left.SelectMany(id => figures[id].Now?.Pieces ?? [])], plane, was.Near);

    double Gap(Hatch hatch, ObjectId[][] sources, Func<ObjectId, Figure?> figure) =>
        sources.Index().SelectMany(loop => Gaps([.. Boundary.Edges(hatch, loop.Index)], [.. loop.Item.Select(figure)])).DefaultIfEmpty().Max();

    IEnumerable<double> Gaps(Curve2d[] edges, Figure?[] lines)
    {
        if (lines.Length == 0 || lines.Any(line => line is not { Pieces.Length: > 0 })) return [];
        var whole = new Figure([.. lines.SelectMany(line => line!.Pieces)], []);
        return Parts(edges, whole).Where(part => !whole.Carries(part.Middle, was.Normal, was.Near)).Select(part => part.Length);
    }

    IEnumerable<(Point3d Middle, double Length)> Parts(Curve2d[] edges, Figure whole)
    {
        var cuts = edges.Select(edge => edge.GetInterval()).Select(span => new List<double> { span.LowerBound, span.UpperBound }).ToArray();
        var nearby = new Nearby(edges.Select(Box.Of));
        foreach (var end in whole.Pieces.SelectMany(piece => new[] { piece.StartPoint, piece.EndPoint }).Select(p => p.In(plane)))
            foreach (var i in nearby.Around(end, was.Near).Where(i => edges[i].GetDistanceTo(end) <= was.Near)) cuts[i].Add(edges[i].Nearest(end).Parameter);
        var back = plane.Inverse();
        return from cut in cuts.Index()
               let edge = edges[cut.Index]
               let at = cut.Item.Order().ToArray()
               from part in at.Zip(at.Skip(1))
               let middle = edge.EvaluatePoint((part.First + part.Second) / 2)
               select (new Point3d(middle.X, middle.Y, 0).TransformBy(back), edge.GetLength(part.First, part.Second));
    }

    public Point2d[][] Insides()
    {
        var found = was.Loops.Index().Where(loop => was.Outer[loop.Index]).Select(loop => Inside(loop.Item, was.Sources[loop.Index]).Select(p => p.In(plane)).ToArray()).Where(points => points.Length > 0).ToArray();
        return [.. Enumerable.Range(0, found.Select(points => points.Length).DefaultIfEmpty().Max()).Select(i => found.Select(points => points[Math.Min(i, points.Length - 1)]).ToArray())];
    }

    Side Now(Point3d middle, ObjectId[] sources)
    {
        var side = new Side(middle.In(plane), sources.All(id => figures[id].Was is not null) || sources.Any(id => figures[id].Was?.Carries(middle, was.Normal, was.Near) == true), [], []);
        foreach (var (old, now) in sources.Select(id => figures[id]))
        {
            if (old is null || now is null) continue;
            if (old.Pieces.Length == 0) side.Places.Add((middle + (now.Marks[0] - old.Marks[0])).In(plane));
            foreach (var (i, share) in On(old, middle))
            {
                if (now.Carries(middle, was.Normal, was.Near)) side.Places.Add(middle.In(plane));
                if (now.Pieces.Length != old.Pieces.Length) continue;
                side.Places.Add(Figure.At(now.Pieces[i], share).In(plane));
                if (now.Pieces[i] is LineSegment3d straight) side.Straights.Add((straight.StartPoint.In(plane), straight.EndPoint.In(plane)));
            }
        }
        return side;
    }

    IEnumerable<Face> Faces(Point3d[] loop, ObjectId[] sources)
    {
        var turn = loop.Zip(loop.Skip(1).Append(loop[0]), (a, b) => (a - loop[0]).CrossProduct(b - loop[0]).DotProduct(was.Normal)).Sum() < 0 ? -1 : 1;
        var known = sources.Select(id => figures[id]).Where(f => f is ({ } old, { } now) && now.Pieces.Length == old.Pieces.Length).ToArray();
        return from side in loop.Chunk(3).OrderByDescending(side => side[0].DistanceTo(side[1]))
               from figure in known
               from at in On(figure.Was!, side[1])
               let along = side[2].DistanceTo(side[0]) > was.Near ? side[2] - side[0] : was.Normal.CrossProduct(side[1] - side[0]) * turn
               let way = Math.Sign(along.DotProduct(Figure.Way(figure.Was!.Pieces[at.Piece], at.Share))) * turn
               let inward = was.Normal.CrossProduct(Figure.Way(figure.Now!.Pieces[at.Piece], at.Share)) * way
               where inward.Length > 0
               select new Face(side[1], !ReferenceEquals(figure.Was, figure.Now), figure.Now.Pieces[at.Piece], Figure.At(figure.Now.Pieces[at.Piece], at.Share), inward.GetNormal());
    }

    bool FaceAsBefore(Hatch now) => was.Loops.Index().All(loop =>
    {
        var edges = Boundary.Edges(now, loop.Index).ToArray();
        var ring = Boundary.Outline(now, loop.Index).Select(side => (Start: side.StartPoint.In(plane), End: side.EndPoint.In(plane))).ToArray();
        return Faces(loop.Item, was.Sources[loop.Index]).GroupBy(face => face.Was).All(side => side.Any(face => Places(face, edges).Any(place => ring.Count(edge => edge.Passes(place + Inward(face))) % 2 == 1)));
    });

    Vector2d Inward(Face face) => ((face.Point + face.Inward).In(plane) - face.Point.In(plane)) * (Off * was.Near);

    IEnumerable<Point2d> Places(Face face, Curve2d[] edges)
    {
        var place = face.Point.In(plane);
        if (edges.Any(edge => edge.GetDistanceTo(place) <= was.Near)) return [place];
        if (face.Piece is not LineSegment3d) return [];
        var line = (Start: face.Piece.StartPoint.In(plane), End: face.Piece.EndPoint.In(plane));
        return from edge in edges.OfType<LineSegment2d>()
               where edge.Length > was.Near && line.DistanceTo(edge.StartPoint) <= was.Near && line.DistanceTo(edge.EndPoint) <= was.Near
               select edge.StartPoint + (edge.EndPoint - edge.StartPoint) / 2;
    }

    Point3d[] Inside(Point3d[] loop, ObjectId[] sources)
    {
        var pieces = sources.SelectMany(id => figures[id].Now?.Pieces ?? []).ToArray();
        var points = from start in Faces(loop, sources).OrderByDescending(face => face.Changed).Take(Tried)
                     let width = Width(start.Point, start.Inward, pieces)
                     where width > 0
                     orderby start.Changed descending, width descending
                     select start.Point + start.Inward * (width / 2);
        var chosen = new List<Point3d>();
        foreach (var point in points)
            if (chosen.Count < Choices && !chosen.Any(c => Sees(c, point, pieces))) chosen.Add(point);
        return [.. chosen];
    }

    IEnumerable<(int Piece, double Share)> On(Figure figure, Point3d point) => figure.At(point, was.Normal, was.Near);

    double Width(Point3d from, Vector3d inward, Curve3d[] pieces)
    {
        using var ray = new Ray3d(from, inward);
        return pieces.SelectMany(piece => Meets(ray, piece)).Select(p => p.DistanceTo(from)).Where(d => d > Off * was.Near).DefaultIfEmpty().Min();
    }

    bool Sees(Point3d one, Point3d other, Curve3d[] pieces)
    {
        using var between = new LineSegment3d(one, other);
        return !pieces.Any(piece => Meets(between, piece).Length > 0);
    }

    Point3d[] Meets(Curve3d line, Curve3d piece)
    {
        using var meet = new CurveCurveIntersector3d(line, piece, was.Normal);
        return [.. Enumerable.Range(0, meet.NumberOfIntersectionPoints).Select(meet.GetIntersectionPoint)];
    }
}
