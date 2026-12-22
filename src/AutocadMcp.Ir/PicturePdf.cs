using System.Globalization;
using System.IO.Compression;
using System.Runtime.Versioning;
using System.Text;

namespace AutocadMcp.Ir;

[SupportedOSPlatform("windows")]
public static class PicturePdf
{
    const int LongSide = 1190;

    public static PictureSize Save(Picture picture, string path)
    {
        var frame = new PixelFrame(picture, LongSide);
        var packed = new MemoryStream();
        using (var content = new StreamWriter(new ZLibStream(packed, CompressionLevel.Optimal, true), Encoding.ASCII, 1 << 16))
        {
            content.Write($"1 0 0 -1 0 {frame.Height} cm 1 J 1 j\n");
            foreach (var shape in frame.Paths()) Draw(content, shape);
        }

        using var file = File.Create(path);
        var offsets = new List<long>();
        void Text(string text) => file.Write(Encoding.Latin1.GetBytes(text));
        void Object(string body)
        {
            offsets.Add(file.Position);
            Text($"{offsets.Count} 0 obj\n{body}\nendobj\n");
        }

        Text("%PDF-1.4\n");
        Object("<< /Type /Catalog /Pages 2 0 R >>");
        Object("<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        Object($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {frame.Width} {frame.Height}] /Contents 4 0 R /Resources << >> >>");
        offsets.Add(file.Position);
        Text($"4 0 obj\n<< /Length {packed.Length} /Filter /FlateDecode >>\nstream\n");
        packed.WriteTo(file);
        Text("\nendstream\nendobj\n");
        var table = file.Position;
        Text($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets) Text($"{offset:D10} 00000 n \n");
        Text($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{table}\n%%EOF\n");
        return new PictureSize(frame.Width, frame.Height);
    }

    static void Draw(TextWriter to, PixelPath shape)
    {
        if (shape.Fill is { } fill) to.Write($"{Colour(fill)} rg ");
        if (shape.Stroke is { } stroke) to.Write($"{Colour(stroke)} RG {Number(shape.Width)} w ");
        for (var i = 0; i < shape.Points.Count;)
        {
            var type = shape.Types[i] & 7;
            var last = type == PixelPath.Curve ? i + 2 : i;
            for (var at = i; at <= last; at++) to.Write($"{Number(shape.Points[at].X)} {Number(shape.Points[at].Y)} ");
            to.Write(type switch { PixelPath.Start => "m ", PixelPath.Line => "l ", _ => "c " });
            if ((shape.Types[last] & PixelPath.Close) != 0) to.Write("h ");
            i = last + 1;
        }
        to.Write(shape.Fill is null ? "S\n" : shape.Stroke is null ? "f\n" : "B\n");
    }

    static string Number(float value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    static string Colour(uint argb) => string.Create(CultureInfo.InvariantCulture, $"{(argb >> 16 & 255) / 255.0:0.###} {(argb >> 8 & 255) / 255.0:0.###} {(argb & 255) / 255.0:0.###}");
}
