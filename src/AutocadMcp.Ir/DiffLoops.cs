using System.Text.Json;
using System.Text.Json.Nodes;

namespace AutocadMcp.Ir;

static class DiffLoops
{
    public static bool RotateVertices(JsonObject loop)
    {
        if (!Closed(loop) || loop["vertices"] is not JsonArray { Count: >= 3 } vertices) return false;
        var keys = new List<(double X, double Y, double Bulge)>(vertices.Count);
        foreach (var vertex in vertices)
        {
            if (Key(vertex) is not { } key) return false;
            keys.Add(key);
        }
        var first = keys[0];
        var last = keys[^1];
        if (first.X != last.X || first.Y != last.Y || last.Bulge != 0) return false;

        var count = vertices.Count - 1;
        var start = Smallest(count, (a, b) => keys[a].CompareTo(keys[b]));
        var turned = new JsonArray();
        for (var i = 0; i < count; i++)
        {
            var at = (start + i) % count;
            var (x, y, bulge) = keys[at];
            var point = new JsonArray(x, y);
            if (vertices[at] is JsonObject { } vertex && vertex["point"] is JsonArray { Count: >= 3 } full)
            {
                var rest = full.Skip(2).Select(z => Number(z)).ToArray();
                if (rest.All(z => z is not null))
                    foreach (var z in rest) point.Add((JsonNode)DiffValues.Round(z!.Value, 6));
            }
            turned.Add((JsonNode)new JsonObject { ["point"] = point, ["bulge"] = bulge });
        }
        loop["vertices"] = turned;
        return true;
    }

    static bool Closed(JsonObject loop) => loop["closed"] is JsonValue value && value.GetValueKind() switch
    {
        JsonValueKind.True => true,
        JsonValueKind.Number => value.GetValue<double>() != 0,
        _ => false
    };

    static int Smallest(int count, Comparison<int> compare)
    {
        var best = 0;
        for (var candidate = 1; candidate < count; candidate++)
        {
            var order = 0;
            for (var i = 0; i < count && order == 0; i++) order = compare((candidate + i) % count, (best + i) % count);
            if (order < 0) best = candidate;
        }
        return best;
    }

    static (double, double, double)? Key(JsonNode? vertex)
    {
        JsonNode? x, y, bulge = null;
        if (vertex is JsonObject map)
        {
            if (map["point"] is not JsonArray { Count: >= 2 } point) return null;
            (x, y, bulge) = (point[0], point[1], map["bulge"]);
        }
        else if (vertex is JsonArray { Count: >= 2 } list) (x, y, bulge) = (list[0], list[1], list.Count >= 3 ? list[2] : null);
        else return null;
        var turn = bulge is null ? 0 : Number(bulge);
        return Number(x) is { } a && Number(y) is { } b && turn is { } c ? (DiffValues.Round(a, 6), DiffValues.Round(b, 6), DiffValues.Round(c, 6)) : null;
    }

    static double? Number(JsonNode? node) => node is JsonValue value && value.GetValueKind() is JsonValueKind.Number ? value.GetValue<double>() : null;

    public static bool SplitSplines(JsonObject loop)
    {
        if (loop["edges"] is not JsonArray { Count: > 0 } edges) return false;
        var parsed = new List<Curve>(edges.Count);
        foreach (var edge in edges)
        {
            if (Curve.Parse(edge) is not { } curve) return false;
            parsed.Add(curve);
        }
        var pieces = parsed.SelectMany(c => c.Beziers()).ToList();
        if (Closed(loop) && pieces.Count > 0)
        {
            var start = Smallest(pieces.Count, (a, b) => pieces[a].CompareTo(pieces[b]));
            pieces = [.. pieces.Skip(start), .. pieces.Take(start)];
        }
        loop["edges"] = new JsonArray([.. pieces.Select(p => (JsonNode?)p.Json())]);
        return true;
    }

    sealed record Piece(int Degree, double[][] Control, double[]? Weights) : IComparable<Piece>
    {
        public JsonObject Json()
        {
            var json = new JsonObject
            {
                ["type"] = "spline_bezier",
                ["degree"] = Degree,
                ["control"] = new JsonArray([.. Control.Select(p => (JsonNode?)new JsonArray(p[0], p[1]))])
            };
            if (Weights is not null) json["weights"] = new JsonArray([.. Weights.Select(w => (JsonNode?)w)]);
            return json;
        }

        public int CompareTo(Piece? other)
        {
            var order = Lexical(Control.SelectMany(p => p), other!.Control.SelectMany(p => p));
            if (order == 0) order = Degree.CompareTo(other.Degree);
            return order != 0 ? order : Lexical(Weights ?? [], other.Weights ?? []);
        }

        static int Lexical(IEnumerable<double> a, IEnumerable<double> b)
        {
            using var others = b.GetEnumerator();
            foreach (var value in a)
            {
                if (!others.MoveNext()) return 1;
                var order = value.CompareTo(others.Current);
                if (order != 0) return order;
            }
            return others.MoveNext() ? -1 : 0;
        }
    }

    sealed record Curve(int Degree, List<double[]> Control, List<double> Knots, bool Rational)
    {
        public static Curve? Parse(JsonNode? node)
        {
            if (node is not JsonObject edge || edge["type"] is not JsonValue type || !type.TryGetValue(out string? name) || name != "spline") return null;
            if (edge["degree"] is not JsonValue degreeValue || !int.TryParse(degreeValue.ToJsonString(), out var degree) || degree < 1) return null;
            if (edge["control"] is not JsonArray control || edge["knots"] is not JsonArray knotList) return null;
            if (control.Count < degree + 1 || knotList.Count != control.Count + degree + 1) return null;

            var points = new List<double[]>(control.Count);
            foreach (var item in control)
            {
                if (item is not JsonArray { Count: >= 2 } point || Number(point[0]) is not { } x || Number(point[1]) is not { } y) return null;
                points.Add([x, y]);
            }
            var knots = new List<double>(knotList.Count);
            foreach (var item in knotList)
            {
                if (Number(item) is not { } knot || knots.Count > 0 && knot < knots[^1]) return null;
                knots.Add(knot);
            }

            var weights = edge["weights"] as JsonArray;
            var rational = edge["rational"] is JsonValue flag && flag.GetValueKind() is JsonValueKind.True || weights is { Count: > 0 };
            if (!rational) return new Curve(degree, points, knots, false);
            if (weights is null || weights.Count != control.Count) return null;
            for (var i = 0; i < points.Count; i++)
            {
                if (Number(weights[i]) is not { } w || w <= 0) return null;
                points[i] = [points[i][0] * w, points[i][1] * w, w];
            }
            return new Curve(degree, points, knots, true);
        }

        public IEnumerable<Piece> Beziers()
        {
            var d = Degree;
            var points = Control;
            var knots = Knots;
            var (from, to) = (knots[d], knots[points.Count]);
            foreach (var u in Knots.Where(t => t > from && t < to).Distinct().ToList())
                while (knots.Count(t => t == u) < d)
                    (points, knots) = Insert(points, knots, u);

            for (var i = d; i < points.Count; i++)
            {
                if (!(knots[i] < knots[i + 1])) continue;
                var span = points.GetRange(i - d, d + 1);
                if (!Rational)
                {
                    var control = span.Select(p => new[] { DiffValues.Round(p[0], 6), DiffValues.Round(p[1], 6) }).ToArray();
                    if (!control.All(p => p.SequenceEqual(control[0]))) yield return new Piece(d, control, null);
                }
                else if (span.All(p => p[2] != 0))
                {
                    var control = span.Select(p => new[] { DiffValues.Round(p[0] / p[2], 6), DiffValues.Round(p[1] / p[2], 6) }).ToArray();
                    var weights = span.Select(p => DiffValues.Round(p[2], 6)).ToArray();
                    if (!control.All(p => p.SequenceEqual(control[0])) || !weights.All(w => w == weights[0])) yield return new Piece(d, control, weights);
                }
            }
        }

        (List<double[]>, List<double>) Insert(List<double[]> points, List<double> knots, double u)
        {
            var d = Degree;
            var k = 0;
            while (!(knots[k] <= u && u < knots[k + 1])) k++;
            var next = new List<double[]>(points.Count + 1);
            for (var i = 0; i <= points.Count; i++)
            {
                if (i <= k - d) next.Add(points[i]);
                else if (i > k) next.Add(points[i - 1]);
                else
                {
                    var span = knots[i + d] - knots[i];
                    var alpha = span == 0 ? 0 : (u - knots[i]) / span;
                    next.Add([.. points[i].Select((value, j) => (1 - alpha) * points[i - 1][j] + alpha * value)]);
                }
            }
            return (next, [.. knots.Take(k + 1), u, .. knots.Skip(k + 1)]);
        }
    }
}
