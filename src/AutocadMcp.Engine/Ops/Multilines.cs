using System.ComponentModel;
using System.Text.Json;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using static AutocadMcp.Engine.Ops.Entities;

namespace AutocadMcp.Engine.Ops;

static class Multilines
{
    sealed record Shade(short R, short G, short B);

    sealed record Strand(double Offset, short ColorIndex = 256, Shade? TrueColor = null, string Linetype = "ByLayer");

    [Op("write.entity.mline", "Create a multiline, by default in the drawing's current multiline style", Writes = true)]
    static object Create(Job job, [Also("vertices")] Point3d[] points, bool closed = false, double scale = 1, string style = "",
        [Description("Which line of the style runs through the points: 0 the top one, 1 the zero offset, 2 the bottom one")] int justification = 0,
        Vector3d? normal = null, bool startCaps = true, bool endCaps = true, string layer = "")
    {
        var line = new MlineContent(points, closed, scale, style, (MlineJustification)justification, normal, startCaps, endCaps).Make(job);
        return job.Create(line, layer, new { vertex_count = line.NumberOfVertices });
    }

    [Op("write.mlinestyle.create", "Create a multiline style, or change only the given properties of an existing one", Writes = true)]
    static object Style(Job job, string name, string? description = null, [Description("The lines of the style, 1 to 16")] Strand[]? elements = null, bool? filled = null, short? fillColorIndex = null, Shade? fillTrueColor = null,
        bool? showMiters = null, [Description("Radians")] double? startAngle = null, [Description("Radians")] double? endAngle = null,
        bool? startSquareCap = null, bool? startRoundCap = null, bool? startInnerArcs = null, bool? endSquareCap = null, bool? endRoundCap = null, bool? endInnerArcs = null)
    {
        if (elements is { Length: < 1 or > 16 }) throw new OpError("INVALID_ARGUMENT", $"a multiline style has 1 to 16 elements, not {elements.Length}");
        var strands = elements?.Select(e => new MlineStyleElement(e.Offset, Shown(e.ColorIndex, e.TrueColor), Linetype(job, e.Linetype))).ToArray();
        var styles = job.Open<DBDictionary>(job.Db.MLStyleDictionaryId);
        var created = !styles.Contains(Tables.Given(name));
        if (created && strands is null) throw new OpError("MISSING_ARG", "a new multiline style needs elements");
        return Tables.Attempt(() =>
        {
            var style = created ? new MlineStyle() : job.Open<MlineStyle>(styles.GetAt(name), true);
            style.Name = name;
            if (created)
            {
                styles.UpgradeOpen();
                styles.SetAt(name, style);
                job.Tr.AddNewlyCreatedDBObject(style, true);
            }
            if (strands is not null)
            {
                for (var i = style.Elements.Count; i-- > 0;) style.Elements.RemoveAt(i);
                foreach (var strand in strands) style.Elements.Add(strand, false);
            }
            if (description is not null) style.Description = description;
            if (fillColorIndex is not null || fillTrueColor is not null) style.FillColor = Shown(fillColorIndex ?? 256, fillTrueColor);
            if (filled is { } fill) style.Filled = fill;
            if (showMiters is { } miters) style.ShowMiters = miters;
            if (startAngle is { } start) style.StartAngle = start;
            if (endAngle is { } end) style.EndAngle = end;
            if (startSquareCap is { } a) style.StartSquareCap = a;
            if (startRoundCap is { } b) style.StartRoundCap = b;
            if (startInnerArcs is { } c) style.StartInnerArcs = c;
            if (endSquareCap is { } d) style.EndSquareCap = d;
            if (endRoundCap is { } e) style.EndRoundCap = e;
            if (endInnerArcs is { } f) style.EndInnerArcs = f;
        }, status => new { created = created && status == 0, updated = !created && status == 0, errorstatus = status, name, mline_styles_after = styles.Count });
    }

    static Color Shown(short index, Shade? rgb) => rgb is null ? Color.FromColorIndex(ColorMethod.ByAci, index) : Color.FromRgb((byte)rgb.R, (byte)rgb.G, (byte)rgb.B);

    static ObjectId Linetype(Job job, string name) =>
        Tables.Linetype(job, name) is { IsNull: false } found ? found : throw new OpError("LINETYPE_NOT_FOUND", $"linetype '{name}' is neither in the drawing nor in acad.lin");

    public static void Describe(Utf8JsonWriter w, MlineStyle style, Func<ObjectId, string> linetype)
    {
        w.Put("handle", style.Handle).Put("name", style.Name).Put("description", style.Description).Put("filled", style.Filled);
        Coloured(w, style.FillColor, "fill_");
        w.Put("show_miters", style.ShowMiters).Put("start_angle", style.StartAngle).Put("end_angle", style.EndAngle)
            .Put("start_square_cap", style.StartSquareCap).Put("start_round_cap", style.StartRoundCap).Put("start_inner_arcs", style.StartInnerArcs)
            .Put("end_square_cap", style.EndSquareCap).Put("end_round_cap", style.EndRoundCap).Put("end_inner_arcs", style.EndInnerArcs);
        using var _ = w.List("elements");
        foreach (MlineStyleElement element in style.Elements)
            using (w.Object())
            {
                w.Put("offset", element.Offset);
                Coloured(w, element.Color);
                w.Put("linetype", linetype(element.LinetypeId));
            }
    }

    public static Mline Uncut(Database db, Point3d[] points, bool closed, double scale, ObjectId style, MlineJustification justification, Vector3d normal, bool startCaps, bool endCaps)
    {
        var line = new Mline();
        line.SetDatabaseDefaults(db);
        line.Normal = normal;
        line.Style = style;
        line.Justification = justification;
        line.Scale = scale;
        foreach (var p in points) line.AppendSegment(p);
        line.IsClosed = closed;
        line.SupressStartCaps = !startCaps;
        line.SupressEndCaps = !endCaps;
        return line;
    }

    public static bool Redrawable(Mline line)
    {
        try
        {
            using var again = Uncut(line.Database, [.. Enumerable.Range(0, line.NumberOfVertices).Select(line.VertexAt)], line.IsClosed, line.Scale, line.Style, line.Justification, line.Normal, !line.SupressStartCaps, !line.SupressEndCaps);
            var (length, expected) = (Drawn(line), Drawn(again));
            return Math.Abs(length - expected) <= 1e-6 * expected;
        }
        catch (Autodesk.AutoCAD.Runtime.Exception) { return false; }
    }

    static double Drawn(Mline line)
    {
        using var parts = new DBObjectCollection();
        line.Explode(parts);
        var length = 0.0;
        foreach (DBObject part in parts)
            using (part)
                if (part is Curve curve) length += curve.GetDistanceAtParameter(curve.EndParam);
        return length;
    }

    static void Coloured(Utf8JsonWriter w, Color color, string of = "")
    {
        w.Put($"{of}color_index", color.ColorIndex);
        if (color.IsByColor)
            using (w.Object($"{of}true_color")) w.Put("r", color.Red).Put("g", color.Green).Put("b", color.Blue);
    }
}

sealed record MlineContent(Point3d[]? Points = null, bool Closed = false, double Scale = 1, string Style = "", MlineJustification Justification = MlineJustification.Top, Vector3d? Normal = null, bool StartCaps = true, bool EndCaps = true) : Content
{
    protected override Entity Build(Job job) => Make(job);

    public Mline Make(Job job)
    {
        if (Points is not { Length: > 1 }) throw Missing("points needs at least 2 points");
        if (Scale == 0) throw new OpError("INVALID_ARGUMENT", "scale must not be 0");
        if (!Enum.IsDefined(Justification)) throw new OpError("INVALID_ARGUMENT", "justification must be 0, 1 or 2");
        var up = Try("MLINE_BUILD_FAILED", () => (Normal ?? Vector3d.ZAxis).GetNormal());
        Level(Points.Select(p => p.GetAsVector().DotProduct(up)));
        var style = StyleOf(job);
        return Try("MLINE_BUILD_FAILED", () => Multilines.Uncut(job.Db, Points, Closed, Scale, style, Justification, up, StartCaps, EndCaps));
    }

    ObjectId StyleOf(Job job)
    {
        if (Style.Length == 0) return job.Db.CmlstyleID;
        var styles = job.Open<DBDictionary>(job.Db.MLStyleDictionaryId);
        return styles.Contains(Style) ? styles.GetAt(Style) : throw new OpError("MLINESTYLE_NOT_FOUND", $"no multiline style named '{Style}'");
    }
}
