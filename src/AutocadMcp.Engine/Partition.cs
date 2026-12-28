using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace AutocadMcp.Engine;

sealed class Partition
{
    const int Chords = 16, Edge = 0;

    readonly record struct Cut(double At, bool OnEdge, Point2d Place);
    readonly record struct Chord(Curve3d Piece, double From, double To, Point2d Start, Point2d End);

    readonly Matrix3d plane;
    readonly double near;
    readonly Curve2d[] edges;
    readonly Nearby nearby;
    readonly (Point2d Start, Point2d End)[] ring;
    readonly Chord[] chords;
    readonly List<Point2d> places = [default];
    readonly List<int> joined = [Edge];

    Partition(Hatch hatch, Curve3d[] lines, Matrix3d plane, double near)
    {
        (this.plane, this.near) = (plane, near);
        edges = [.. Enumerable.Range(0, hatch.NumberOfLoops).SelectMany(i => Boundary.Edges(hatch, i))];
        nearby = new(edges.Select(Box.Of));
        ring = [.. Boundary.Outline(hatch).Select(side => (side.StartPoint.In(plane), side.EndPoint.In(plane)))];
        chords = [.. lines.SelectMany(Along)];
    }

    public static bool Divides(Hatch hatch, Curve3d[] lines, Matrix3d plane, double near) => lines.Length > 0 && new Partition(hatch, lines, plane, near).Closes();

    IEnumerable<Chord> Along(Curve3d piece)
    {
        var count = piece is LineSegment3d ? 1 : Chords;
        return Enumerable.Range(0, count).Select(i => ((double)i / count, (i + 1d) / count)).Select(at => new Chord(piece, at.Item1, at.Item2, At(piece, at.Item1), At(piece, at.Item2)));
    }

    Point2d At(Curve3d piece, double share) => Figure.At(piece, share).In(plane);

    bool Closes()
    {
        var seen = new List<Point2d>();
        foreach (var chord in chords)
            foreach (var (from, to) in Parts(chord))
            {
                var middle = At(chord.Piece, chord.From + (chord.To - chord.From) * (from.At + to.At) / 2);
                if (!IsWithin(middle) || seen.Any(p => p.GetDistanceTo(middle) <= near)) continue;
                seen.Add(middle);
                if (!Join(from.OnEdge ? Edge : Node(from.Place), to.OnEdge ? Edge : Node(to.Place))) return true;
            }
        return false;
    }

    IEnumerable<(Cut From, Cut To)> Parts(Chord chord)
    {
        var (line, way) = ((chord.Start, chord.End), chord.End - chord.Start);
        var others = chords.Where(other => other != chord).SelectMany(other => new[] { line.MeetsAt((other.Start, other.End)), Beside(other.Start), Beside(other.End) });
        var cuts = ring.Select(side => (At: line.MeetsAt(side), OnEdge: true)).Concat(others.Select(at => (At: at, OnEdge: false)))
            .Where(cut => cut.At is > 0 and < 1).Append((0, false)).Append((1, false))
            .Select(cut => new Cut(cut.At ?? 0, cut.OnEdge, chord.Start + way * (cut.At ?? 0))).OrderBy(cut => cut.At).ToArray();
        return cuts.Zip(cuts.Skip(1)).Where(part => part.First.Place.GetDistanceTo(part.Second.Place) > near);

        double? Beside(Point2d end) => line.DistanceTo(end) <= near ? (end - chord.Start).DotProduct(way) / way.LengthSqrd : null;
    }

    bool IsOnEdge(Point2d p) => nearby.Around(p, near).Any(i => edges[i].GetDistanceTo(p) <= near);

    bool IsWithin(Point2d p) => !IsOnEdge(p) && ring.Count(side => side.Passes(p)) % 2 == 1;

    int Node(Point2d place)
    {
        if (IsOnEdge(place)) return Edge;
        var known = places.FindIndex(1, p => p.GetDistanceTo(place) <= near);
        if (known > 0) return known;
        places.Add(place);
        joined.Add(places.Count - 1);
        return places.Count - 1;
    }

    bool Join(int one, int other)
    {
        (one, other) = (Root(one), Root(other));
        joined[one] = other;
        return one != other;
    }

    int Root(int node) => joined[node] == node ? node : joined[node] = Root(joined[node]);
}
