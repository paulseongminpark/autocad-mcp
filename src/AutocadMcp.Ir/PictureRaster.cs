using System.Runtime.Versioning;
using static AutocadMcp.Ir.PictureGdi;

namespace AutocadMcp.Ir;

public sealed record PictureSize(int Width, int Height, int Undrawn = 0);

[SupportedOSPlatform("windows")]
public static class PictureRaster
{
    const int LongSide = 2000, Rgb32 = 0x22009, AntiAlias = 4, Winding = 1, PixelUnit = 2;

    static readonly Guid Png = new("557cf406-1a04-11d3-9a73-0000f81ef32e");
    static readonly Guid Jpeg = new("557cf401-1a04-11d3-9a73-0000f81ef32e");

    public static PictureSize SavePng(Picture picture, string path) => Save(picture, path, Png);

    public static PictureSize SaveJpeg(Picture picture, string path) => Save(picture, path, Jpeg);

    static PictureSize Save(Picture picture, string path, Guid encoder)
    {
        Ready();
        var frame = new PixelFrame(picture, LongSide);
        Check(GdipCreateBitmapFromScan0(frame.Width, frame.Height, 0, Rgb32, 0, out var bitmap));
        nint graphics = 0;
        var pens = new Dictionary<(uint, float), nint>();
        var brushes = new Dictionary<uint, nint>();
        try
        {
            Check(GdipGetImageGraphicsContext(bitmap, out graphics));
            Check(GdipSetSmoothingMode(graphics, AntiAlias));
            Check(GdipGraphicsClear(graphics, 0xFFFFFFFF));
            var undrawn = 0;
            foreach (var shape in frame.Paths())
            {
                Check(GdipCreatePath2([.. shape.Points], [.. shape.Types], shape.Points.Count, Winding, out var outline));
                var status = 0;
                if (shape.Fill is { } fill)
                {
                    if (!brushes.TryGetValue(fill, out var brush))
                    {
                        Check(GdipCreateSolidFill(fill, out brush));
                        brushes[fill] = brush;
                    }
                    status |= GdipFillPath(graphics, brush, outline);
                }
                if (shape.Stroke is { } stroke)
                {
                    if (!pens.TryGetValue((stroke, shape.Width), out var pen))
                    {
                        Check(GdipCreatePen1(stroke, shape.Width, PixelUnit, out pen));
                        pens[(stroke, shape.Width)] = pen;
                    }
                    status |= GdipDrawPath(graphics, pen, outline);
                }
                _ = GdipDeletePath(outline);
                if (status != 0) undrawn++;
            }
            Check(GdipSaveImageToFile(bitmap, Path.GetFullPath(path), in encoder, 0));
            return new PictureSize(frame.Width, frame.Height, undrawn);
        }
        finally
        {
            foreach (var pen in pens.Values) _ = GdipDeletePen(pen);
            foreach (var brush in brushes.Values) _ = GdipDeleteBrush(brush);
            if (graphics != 0) _ = GdipDeleteGraphics(graphics);
            _ = GdipDisposeImage(bitmap);
        }
    }
}
