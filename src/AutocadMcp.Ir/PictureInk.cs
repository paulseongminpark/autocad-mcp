using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace AutocadMcp.Ir;

[StructLayout(LayoutKind.Sequential)]
readonly record struct PixelPoint(float X, float Y);

sealed class PixelPath
{
    public const byte Start = 0, Line = 1, Curve = 3, Close = 0x80;

    public List<PixelPoint> Points { get; } = [];
    public List<byte> Types { get; } = [];
    public uint? Stroke { get; init; }
    public float Width { get; init; }
    public uint? Fill { get; init; }

    public void Add(PixelPoint point, byte type)
    {
        Points.Add(point);
        Types.Add(type);
    }

    public void Closed() => Types[^1] |= Close;
}

[SupportedOSPlatform("windows")]
sealed class PixelFrame
{
    const uint Black = 0xFF000000, Dark = 0xFF1A1A1A, Red = 0xFFE00000, TextGrey = 0xFF222222, LabelGrey = 0xFF555555;
    const double Far = 1e6;

    readonly Picture picture;
    readonly double scale;

    public PixelFrame(Picture picture, int longSide)
    {
        this.picture = picture;
        scale = longSide / Math.Max(picture.Width, picture.Height);
        Width = Math.Max(1, (int)Math.Round(picture.Width * scale));
        Height = Math.Max(1, (int)Math.Round(picture.Height * scale));
    }

    public int Width { get; }

    public int Height { get; }

    public IEnumerable<PixelPath> Paths()
    {
        var line = (float)(picture.LineWidth * scale);
        foreach (var figure in picture.Figures)
        {
            var stroke = figure.Highlighted ? Red : Dark;
            var width = figure.Highlighted ? line * 3 : line;
            foreach (var mark in figure.Marks)
            {
                var at = mark.At;
                if (mark.Shape is Shape.Text or Shape.Label)
                {
                    var text = mark.Shape is Shape.Text;
                    var lit = text && figure.Highlighted;
                    var path = new PixelPath { Fill = text ? TextGrey : LabelGrey, Stroke = lit ? Red : null, Width = line * 1.5f };
                    PictureGdi.Outline(path, mark.Text!.ReplaceLineEndings(" "), At(at[0], at[1]), (float)Math.Min(at[2] * scale, Far));
                    if (path.Points.Count > 0) yield return path;
                    continue;
                }
                var drawn = mark.Shape switch
                {
                    Shape.Dot => new PixelPath { Fill = Black, Stroke = stroke, Width = width },
                    Shape.TextDot => new PixelPath { Fill = Black, Stroke = figure.Highlighted ? Red : null, Width = line * 1.5f },
                    _ => new PixelPath { Stroke = stroke, Width = width }
                };
                switch (mark.Shape)
                {
                    case Shape.Line:
                        drawn.Add(At(at[0], at[1]), PixelPath.Start);
                        drawn.Add(At(at[2], at[3]), PixelPath.Line);
                        break;
                    case Shape.Polyline or Shape.Polygon:
                        for (var i = 0; i < at.Length; i += 2) drawn.Add(At(at[i], at[i + 1]), i == 0 ? PixelPath.Start : PixelPath.Line);
                        if (mark.Shape is Shape.Polygon) drawn.Closed();
                        break;
                    case Shape.Rect:
                        drawn.Add(At(at[0], at[1]), PixelPath.Start);
                        drawn.Add(At(at[0] + at[2], at[1]), PixelPath.Line);
                        drawn.Add(At(at[0] + at[2], at[1] + at[3]), PixelPath.Line);
                        drawn.Add(At(at[0], at[1] + at[3]), PixelPath.Line);
                        drawn.Closed();
                        break;
                    case Shape.Arc:
                        Sweep(drawn, at[0], at[1], at[2], at[3], at[4]);
                        break;
                    default:
                        Sweep(drawn, at[0], at[1], mark.Shape is Shape.Circle ? at[2] : Math.Max(at[2], 0.5 / scale), 0, 2 * Math.PI);
                        drawn.Closed();
                        break;
                }
                yield return drawn;
            }
        }
    }

    PixelPoint At(double x, double y) => new(
        (float)Math.Clamp((x - picture.Left) * scale, -Far, Far),
        (float)Math.Clamp((picture.Bottom + picture.Height - y) * scale, -Far, Far));

    void Sweep(PixelPath path, double cx, double cy, double radius, double start, double sweep)
    {
        var pieces = Math.Max(1, (int)Math.Ceiling(Math.Min(sweep, 2 * Math.PI) / (Math.PI / 8)));
        var step = sweep / pieces;
        var reach = 4.0 / 3 * Math.Tan(step / 4) * radius;
        for (var i = 0; i < pieces; i++)
        {
            var (a, b) = (start + i * step, start + (i + 1) * step);
            var (cosA, sinA, cosB, sinB) = (Math.Cos(a), Math.Sin(a), Math.Cos(b), Math.Sin(b));
            if (i == 0) path.Add(At(cx + radius * cosA, cy + radius * sinA), PixelPath.Start);
            path.Add(At(cx + radius * cosA - reach * sinA, cy + radius * sinA + reach * cosA), PixelPath.Curve);
            path.Add(At(cx + radius * cosB + reach * sinB, cy + radius * sinB - reach * cosB), PixelPath.Curve);
            path.Add(At(cx + radius * cosB, cy + radius * sinB), PixelPath.Curve);
        }
    }
}
