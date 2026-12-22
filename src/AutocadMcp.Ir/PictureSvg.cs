using System.Globalization;
using System.Text;

namespace AutocadMcp.Ir;

public static class PictureSvg
{
    public static void Save(Picture picture, string path)
    {
        using var file = new StreamWriter(path, false, new UTF8Encoding(false), 1 << 16) { NewLine = "\n" };
        Write(picture, file);
    }

    public static void Write(Picture picture, TextWriter to)
    {
        var (x, y, w, h) = (picture.Left, picture.Bottom, picture.Width, picture.Height);
        var plain = $"stroke=\"#1a1a1a\" stroke-width=\"{Number(picture.LineWidth)}\"";
        var bright = $"stroke=\"#e00000\" stroke-width=\"{Number(picture.LineWidth * 3)}\"";
        var brightText = $"stroke=\"#e00000\" stroke-width=\"{Number(picture.LineWidth * 1.5)}\"";
        var box = $"x=\"{Number(x)}\" y=\"{Number(y)}\" width=\"{Number(w)}\" height=\"{Number(h)}\"";

        to.WriteLine("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
        to.WriteLine($"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"{Number(x)} {Number(y)} {Number(w)} {Number(h)}\" width=\"1000\" height=\"{Number(1000 * (h / w))}\">");
        to.WriteLine($"<rect {box} fill=\"#ffffff\"/>");
        to.WriteLine($"<g transform=\"translate(0,{Number(y + y + h)}) scale(1,-1)\">");
        foreach (var figure in picture.Figures)
        {
            to.WriteLine($"<g class=\"{(figure.Highlighted ? "hl" : "ent")}\" data-handle=\"{Escaped(figure.Handle)}\" data-kind=\"{Escaped(figure.Kind)}\">");
            foreach (var mark in figure.Marks)
                to.WriteLine(Element(mark, figure.Highlighted ? bright : plain, figure.Highlighted ? brightText : ""));
            to.WriteLine("</g>");
        }
        to.WriteLine("</g>");
        to.WriteLine("</svg>");
    }

    static string Element(Mark mark, string line, string text)
    {
        var at = mark.At;
        return mark.Shape switch
        {
            Shape.Line => $"<line x1=\"{Number(at[0])}\" y1=\"{Number(at[1])}\" x2=\"{Number(at[2])}\" y2=\"{Number(at[3])}\" {line}/>",
            Shape.Circle => $"<circle cx=\"{Number(at[0])}\" cy=\"{Number(at[1])}\" r=\"{Number(at[2])}\" fill=\"none\" {line}/>",
            Shape.Arc => Arc(at, line),
            Shape.Polyline => $"<polyline points=\"{Points(at)}\" fill=\"none\" {line}/>",
            Shape.Polygon => $"<polygon points=\"{Points(at)}\" fill=\"none\" {line}/>",
            Shape.Rect => $"<rect x=\"{Number(at[0])}\" y=\"{Number(at[1])}\" width=\"{Number(at[2])}\" height=\"{Number(at[3])}\" fill=\"none\" {line}/>",
            Shape.Dot => $"<circle cx=\"{Number(at[0])}\" cy=\"{Number(at[1])}\" r=\"{Number(at[2])}\" {line}/>",
            Shape.TextDot => $"<circle cx=\"{Number(at[0])}\" cy=\"{Number(at[1])}\" r=\"{Number(at[2])}\" {text}/>",
            Shape.Text => $"<text x=\"0\" y=\"0\" font-size=\"{Number(at[2])}\" fill=\"#222\" transform=\"translate({Number(at[0])},{Number(at[1])}) scale(1,-1)\" {text}>{Escaped(mark.Text!)}</text>",
            _ => $"<text x=\"0\" y=\"0\" font-size=\"{Number(at[2])}\" fill=\"#555\" transform=\"translate({Number(at[0])},{Number(at[1])}) scale(1,-1)\">{Escaped(mark.Text!)}</text>"
        };
    }

    static string Arc(double[] at, string line)
    {
        var (cx, cy, r, start, sweep) = (at[0], at[1], at[2], at[3], at[4]);
        var from = $"{Number(cx + r * Math.Cos(start))} {Number(cy + r * Math.Sin(start))}";
        var to = $"{Number(cx + r * Math.Cos(start + sweep))} {Number(cy + r * Math.Sin(start + sweep))}";
        return $"<path d=\"M {from} A {Number(r)} {Number(r)} 0 {(sweep > Math.PI ? 1 : 0)} 1 {to}\" fill=\"none\" {line}/>";
    }

    static string Points(double[] at)
    {
        var points = new StringBuilder(at.Length * 8);
        for (var i = 0; i < at.Length; i += 2)
            points.Append(i == 0 ? "" : " ").Append(Number(at[i])).Append(',').Append(Number(at[i + 1]));
        return points.ToString();
    }

    public static string Number(double value)
    {
        if (!double.IsFinite(value)) return "0";
        var text = value.ToString("F4", CultureInfo.InvariantCulture).TrimEnd('0').TrimEnd('.');
        return text is "" or "-0" ? "0" : text;
    }

    static string Escaped(string text)
    {
        var escaped = new StringBuilder(text.Length);
        foreach (var c in text)
            _ = c switch
            {
                '&' => escaped.Append("&amp;"),
                '<' => escaped.Append("&lt;"),
                '>' => escaped.Append("&gt;"),
                '"' => escaped.Append("&quot;"),
                < ' ' when c is not ('\t' or '\n' or '\r') => escaped,
                _ => escaped.Append(c)
            };
        return escaped.ToString();
    }
}
