using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace AutocadMcp.Ir;

[SupportedOSPlatform("windows")]
static class PictureGdi
{
    const string Library = "gdiplus.dll";

    static readonly Lazy<(nint Family, nint Format, float Ascent)> Font = new(() =>
    {
        var input = new StartupInput { Version = 1 };
        Check(GdiplusStartup(out _, in input, 0));
        if (GdipCreateFontFamilyFromName("Malgun Gothic", 0, out var family) != 0) Check(GdipGetGenericFontFamilySansSerif(out family));
        Check(GdipStringFormatGetGenericTypographic(out var generic));
        Check(GdipCloneStringFormat(generic, out var format));
        Check(GdipSetStringFormatFlags(format, 0x1000 | 0x4000));
        Check(GdipGetCellAscent(family, 0, out var ascent));
        Check(GdipGetEmHeight(family, 0, out var em));
        return (family, format, (float)ascent / em);
    });

    public static void Ready() => _ = Font.Value;

    public static void Check(int status)
    {
        if (status != 0) throw new InvalidOperationException($"GDI+ failed with status {status}");
    }

    public static void Outline(PixelPath into, string text, PixelPoint baseline, float size)
    {
        if (!(size >= 0.5f) || text.Length == 0) return;
        var (family, format, ascent) = Font.Value;
        Check(GdipCreatePath(1, out var path));
        try
        {
            var box = new Box { X = baseline.X, Y = baseline.Y - size * ascent };
            if (GdipAddPathString(path, text, text.Length, family, 0, size, in box, format) != 0) return;
            Check(GdipGetPointCount(path, out var count));
            if (count == 0) return;
            var points = new PixelPoint[count];
            var types = new byte[count];
            Check(GdipGetPathPoints(path, points, count));
            Check(GdipGetPathTypes(path, types, count));
            for (var i = 0; i < count; i++) into.Add(points[i], types[i]);
        }
        finally
        {
            _ = GdipDeletePath(path);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct StartupInput
    {
        public int Version;
        public nint DebugCallback;
        public int SuppressBackgroundThread;
        public int SuppressExternalCodecs;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Box
    {
        public float X, Y, Width, Height;
    }

    [DllImport(Library)] static extern int GdiplusStartup(out nint token, in StartupInput input, nint output);
    [DllImport(Library, CharSet = CharSet.Unicode)] static extern int GdipCreateFontFamilyFromName(string name, nint collection, out nint family);
    [DllImport(Library)] static extern int GdipGetGenericFontFamilySansSerif(out nint family);
    [DllImport(Library)] static extern int GdipStringFormatGetGenericTypographic(out nint format);
    [DllImport(Library)] static extern int GdipCloneStringFormat(nint format, out nint copy);
    [DllImport(Library)] static extern int GdipSetStringFormatFlags(nint format, int flags);
    [DllImport(Library)] static extern int GdipGetCellAscent(nint family, int style, out ushort ascent);
    [DllImport(Library)] static extern int GdipGetEmHeight(nint family, int style, out ushort height);
    [DllImport(Library, CharSet = CharSet.Unicode)] static extern int GdipAddPathString(nint path, string text, int length, nint family, int style, float size, in Box box, nint format);
    [DllImport(Library)] static extern int GdipCreatePath(int fillMode, out nint path);
    [DllImport(Library)] public static extern int GdipCreatePath2([In] PixelPoint[] points, [In] byte[] types, int count, int fillMode, out nint path);
    [DllImport(Library)] public static extern int GdipDeletePath(nint path);
    [DllImport(Library)] static extern int GdipGetPointCount(nint path, out int count);
    [DllImport(Library)] static extern int GdipGetPathPoints(nint path, [Out] PixelPoint[] points, int count);
    [DllImport(Library)] static extern int GdipGetPathTypes(nint path, [Out] byte[] types, int count);
    [DllImport(Library)] public static extern int GdipCreateBitmapFromScan0(int width, int height, int stride, int format, nint scan0, out nint bitmap);
    [DllImport(Library)] public static extern int GdipGetImageGraphicsContext(nint image, out nint graphics);
    [DllImport(Library)] public static extern int GdipSetSmoothingMode(nint graphics, int mode);
    [DllImport(Library)] public static extern int GdipGraphicsClear(nint graphics, uint argb);
    [DllImport(Library)] public static extern int GdipCreateSolidFill(uint argb, out nint brush);
    [DllImport(Library)] public static extern int GdipDeleteBrush(nint brush);
    [DllImport(Library)] public static extern int GdipFillPath(nint graphics, nint brush, nint path);
    [DllImport(Library)] public static extern int GdipCreatePen1(uint argb, float width, int unit, out nint pen);
    [DllImport(Library)] public static extern int GdipDeletePen(nint pen);
    [DllImport(Library)] public static extern int GdipDrawPath(nint graphics, nint pen, nint path);
    [DllImport(Library)] public static extern int GdipDeleteGraphics(nint graphics);
    [DllImport(Library)] public static extern int GdipDisposeImage(nint image);
    [DllImport(Library, CharSet = CharSet.Unicode)] public static extern int GdipSaveImageToFile(nint image, string path, in Guid encoder, nint parameters);
}
