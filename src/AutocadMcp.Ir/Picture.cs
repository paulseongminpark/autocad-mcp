using System.Text.Json;

namespace AutocadMcp.Ir;

public enum Shape { Line, Circle, Arc, Polyline, Polygon, Rect, Dot, TextDot, Text, Label }

public readonly record struct Mark(Shape Shape, double[] At, string? Text = null);

public sealed record Figure(string Handle, string Kind, bool Highlighted, IReadOnlyList<Mark> Marks);

public sealed record Picture(double Left, double Bottom, double Width, double Height, IReadOnlyList<Figure> Figures)
{
    public double LineWidth => Math.Max(Width, Height) / 1500;

    public int MarkCount => Figures.Sum(f => f.Marks.Count);

    public static Picture Of(JsonElement ir, IReadOnlySet<string>? highlighted = null)
    {
        var list = ir.Get("entities");
        var entities = list.ValueKind is JsonValueKind.Array ? [.. list.EnumerateArray().Where(e => e.ValueKind is JsonValueKind.Object)] : Array.Empty<JsonElement>();

        double left = double.PositiveInfinity, bottom = double.PositiveInfinity, right = double.NegativeInfinity, top = double.NegativeInfinity;
        foreach (var entity in entities)
        {
            if (Box(entity) is not { } box) continue;
            (left, bottom, right, top) = (Math.Min(left, box.Left), Math.Min(bottom, box.Bottom), Math.Max(right, box.Right), Math.Max(top, box.Top));
        }
        if (double.IsPositiveInfinity(left)) (left, bottom, right, top) = (0, 0, 1, 1);
        var width = right - left > 0 ? right - left : 1;
        var height = top - bottom > 0 ? top - bottom : 1;
        var margin = 0.02 * Math.Max(width, height);
        var (x, y, w, h) = (left - margin, bottom - margin, width + 2 * margin, height + 2 * margin);

        var span = Math.Max(w, h);
        var figures = new List<Figure>(entities.Length);
        foreach (var entity in entities)
        {
            var geometry = entity.Get("geometry");
            var kind = geometry.Get("kind");
            var name = kind.Str() ?? "None";
            var handle = entity.Get("handle") is { ValueKind: not JsonValueKind.Undefined } h0 ? h0.Str() ?? (h0.Absent() ? "None" : h0.GetRawText()) : "";
            var marks = Marks(entity, geometry, name, span / 250, span / 200);
            if (marks.Count > 0) figures.Add(new Figure(handle, name, highlighted?.Contains(handle) == true, marks));
        }
        return new Picture(x, y, w, h, figures);
    }

    static List<Mark> Marks(JsonElement entity, JsonElement geometry, string kind, double marker, double textHeight)
    {
        var marks = new List<Mark>(1);
        switch (kind)
        {
            case "line":
                if (Point(geometry.Get("start")) is { } a && Point(geometry.Get("end")) is { } b) marks.Add(new(Shape.Line, [a.X, a.Y, b.X, b.Y]));
                break;
            case "circle":
                if (Point(geometry.Get("center")) is { } c && Number(geometry.Get("radius")) is > 0 and var r) marks.Add(new(Shape.Circle, [c.X, c.Y, r]));
                break;
            case "arc":
                Arc(geometry, marks);
                break;
            case "lwpolyline" or "polyline":
                Polyline(geometry, kind == "lwpolyline", marks);
                if (marks.Count == 0) Footprint(entity, marks);
                break;
            case "block_reference":
                if (Point(geometry.Get("position")) is not { } at) break;
                marks.Add(new(Shape.Line, [at.X - marker, at.Y, at.X + marker, at.Y]));
                marks.Add(new(Shape.Line, [at.X, at.Y - marker, at.X, at.Y + marker]));
                if (geometry.Get("block_name").Str() is { Length: > 0 } block) marks.Add(new(Shape.Label, [at.X + marker * 1.3, at.Y, marker * 1.2], block));
                break;
            case "text" or "mtext":
                if (Point(geometry.Get("position")) is not { } where) break;
                var height = Number(geometry.Get("height")) is { } given && given != 0 ? given : textHeight;
                marks.Add(geometry.Get("text").Str() is { Length: > 0 } text
                    ? new(Shape.Text, [where.X, where.Y, height], text)
                    : new(Shape.TextDot, [where.X, where.Y, height * 0.25]));
                break;
            default:
                Footprint(entity, marks);
                break;
        }
        return marks;
    }

    static void Arc(JsonElement geometry, List<Mark> marks)
    {
        if (Point(geometry.Get("center")) is not { } c || Number(geometry.Get("radius")) is not (> 0 and var r)) return;
        if (Number(geometry.Get("start_angle")) is not { } start || Number(geometry.Get("end_angle")) is not { } end) return;
        var sweep = end - start;
        if (sweep <= 0) sweep += Math.Ceiling(-sweep / (2 * Math.PI)) * 2 * Math.PI;
        if (sweep <= 0) sweep += 2 * Math.PI;
        marks.Add(sweep >= 2 * Math.PI - 1e-9 ? new(Shape.Circle, [c.X, c.Y, r]) : new(Shape.Arc, [c.X, c.Y, r, start, sweep]));
    }

    static void Polyline(JsonElement geometry, bool closedByDefault, List<Mark> marks)
    {
        var vertices = geometry.Get("vertices");
        if (vertices.ValueKind is not JsonValueKind.Array) return;
        var points = new List<double>(vertices.GetArrayLength() * 2);
        foreach (var vertex in vertices.EnumerateArray())
        {
            if (Point(vertex.ValueKind is JsonValueKind.Object ? vertex.Get("point") : vertex) is not { } p) continue;
            points.Add(p.X);
            points.Add(p.Y);
        }
        if (points.Count < 4) return;
        var closed = geometry.TryGetProperty("closed", out var flag) ? flag.Truthy() : closedByDefault;
        marks.Add(new(closed ? Shape.Polygon : Shape.Polyline, [.. points]));
    }

    static void Footprint(JsonElement entity, List<Mark> marks)
    {
        if (Box(entity) is not { } box) return;
        var (width, height) = (box.Right - box.Left, box.Top - box.Bottom);
        marks.Add(width <= 0 && height <= 0
            ? new(Shape.Dot, [box.Left, box.Bottom, 1])
            : new(Shape.Rect, [box.Left, box.Bottom, Math.Max(width, 0), Math.Max(height, 0)]));
    }

    static (double Left, double Bottom, double Right, double Top)? Box(JsonElement entity)
    {
        var box = entity.Get("bbox");
        if (box.ValueKind is not JsonValueKind.Array || box.GetArrayLength() < 6) return null;
        return Number(box[0]) is { } left && Number(box[1]) is { } bottom && Number(box[3]) is { } right && Number(box[4]) is { } top ? (left, bottom, right, top) : null;
    }

    static double? Number(JsonElement value) => value.ValueKind is JsonValueKind.Number && value.TryGetDouble(out var n) && double.IsFinite(n) ? n : null;

    static (double X, double Y)? Point(JsonElement value) =>
        value.ValueKind is JsonValueKind.Array && value.GetArrayLength() >= 2 && Number(value[0]) is { } x && Number(value[1]) is { } y ? (x, y) : null;
}
