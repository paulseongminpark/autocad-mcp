using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.DatabaseServices.Filters;
using Autodesk.AutoCAD.Geometry;

namespace AutocadMcp.Engine.Ops;

readonly record struct Flat(Point2d From, Point2d To)
{
    public const double Near = 1e-12;

    public Vector2d Span => To - From;
    public bool IsPoint => Span.LengthSqrd <= Near * Near;
    public Point2d At(double t) => new(From.X + Span.X * t, From.Y + Span.Y * t);
    public Flat Part(double from, double to) => new(At(from), At(to));
}

sealed record BlockClip(string Insert, Point3d[] Boundary, bool Inverted)
{
    const double Unlimited = 1e300;

    public static BlockClip? Of(BlockReference insert)
    {
        if (insert.ExtensionDictionary.IsNull) return null;
        using var extension = insert.ExtensionDictionary.Need<DBDictionary>("XCLIP_EXTENSION_OPEN_FAILED");
        if (!extension.Contains("ACAD_FILTER")) return null;
        using var filters = extension.GetAt("ACAD_FILTER").Need<DBDictionary>("XCLIP_FILTER_DICTIONARY_OPEN_FAILED");
        if (!filters.Contains("SPATIAL")) return null;
        using var filter = filters.GetAt("SPATIAL").ReadClip() ?? throw new OpError("XCLIP_SPATIAL_FILTER_OPEN_FAILED", $"could not open the clip of insert {insert.Handle}");
        var clip = filter.Definition;
        if (!clip.Enabled) return null;
        if (!clip.Normal.IsEqualTo(Vector3d.ZAxis)) throw Unsupported("XCLIP_NORMAL_UNSUPPORTED", "its normal is not the world Z axis");
        if (clip.Elevation != 0) throw Unsupported("XCLIP_ELEVATION_UNSUPPORTED", "it has an elevation");
        if (clip is not ({ FrontClip: Unlimited, BackClip: Unlimited } or { FrontClip: 0, BackClip: 0 }))
            throw Unsupported("XCLIP_DEPTH_CLIP_UNSUPPORTED", "it also cuts by depth");
        Point2d[] ring = clip.GetPoints().Cast<Point2d>().ToArray() switch
        {
            [var a, var c] => [a, new(c.X, a.Y), c, new(a.X, c.Y)],
            { Length: > 2 } many => many,
            _ => throw new OpError("XCLIP_BOUNDARY_INVALID", $"the clip of insert {insert.Handle} has fewer than two points")
        };
        var toBlock = filter.OriginalInverseBlockTransform;
        return new(insert.Handle.ToString(), [.. ring.Select(p => new Point3d(p.X, p.Y, 0).TransformBy(toBlock))], filter.Inverted);

        OpError Unsupported(string code, string why) => new(code, $"the clip of insert {insert.Handle} is not supported: {why}");
    }

    public WorldClip In(Matrix3d world)
    {
        var ring = Boundary.Select(p => p.TransformBy(world)).Select(p => new Point2d(p.X, p.Y)).ToArray();
        return Math.Abs(ring.Select((p, i) => WorldClip.Cross(p.GetAsVector(), ring[(i + 1) % ring.Length].GetAsVector())).Sum()) > Flat.Near ? new(Insert, ring, Inverted)
            : throw new OpError("XCLIP_BOUNDARY_DEGENERATE", $"the clip of insert {Insert} has no area in plan");
    }
}

sealed record WorldClip(string Insert, Point2d[] Ring, bool Inverted)
{
    public static double Cross(Vector2d a, Vector2d b) => a.X * b.Y - a.Y * b.X;

    IEnumerable<Flat> Edges => Ring.Select((p, i) => new Flat(p, Ring[(i + 1) % Ring.Length]));

    public IEnumerable<Flat> Keep(Flat line)
    {
        var kept = new List<(double From, double To)>();
        var cuts = Cuts(line);
        for (var i = 0; i + 1 < cuts.Count; i++)
        {
            var (from, to) = (cuts[i], cuts[i + 1]);
            if (Holds(line.At((from + to) / 2)) == Inverted) continue;
            if (kept.Count > 0 && kept[^1].To == from) kept[^1] = (kept[^1].From, to);
            else kept.Add((from, to));
        }
        return kept.Select(k => line.Part(k.From, k.To));
    }

    List<double> Cuts(Flat line)
    {
        var cuts = new List<double> { 0, 1 };
        foreach (var edge in Edges)
        {
            var toEdge = edge.From - line.From;
            var cross = Cross(line.Span, edge.Span);
            if (Math.Abs(cross) > Flat.Near)
            {
                if (OnUnit(Cross(toEdge, line.Span) / cross)) Add(Cross(toEdge, edge.Span) / cross);
            }
            else if (Math.Abs(Cross(toEdge, line.Span)) <= Flat.Near)
                foreach (var end in (Point2d[])[edge.From, edge.To]) Add((end - line.From).DotProduct(line.Span) / line.Span.LengthSqrd);
        }
        cuts.Sort();
        var apart = new List<double>();
        foreach (var t in cuts)
            if (apart.Count == 0 || t - apart[^1] > Flat.Near) apart.Add(t);
        return apart;

        void Add(double t) { if (OnUnit(t)) cuts.Add(Math.Clamp(t, 0, 1)); }
        static bool OnUnit(double t) => t is >= -Flat.Near and <= 1 + Flat.Near;
    }

    bool Holds(Point2d p)
    {
        var inside = false;
        foreach (var edge in Edges)
        {
            if (Touches(edge, p)) return true;
            var (a, b) = edge;
            if (a.Y > p.Y != b.Y > p.Y && p.X < a.X + (p.Y - a.Y) * (b.X - a.X) / (b.Y - a.Y)) inside = !inside;
        }
        return inside;
    }

    static bool Touches(Flat edge, Point2d p)
    {
        var offset = p - edge.From;
        var length = edge.Span.LengthSqrd;
        return Math.Abs(Cross(edge.Span, offset)) <= Flat.Near * Math.Max(1, Math.Sqrt(length))
            && offset.DotProduct(edge.Span) is var along && along >= -Flat.Near && along <= length + Flat.Near;
    }
}
