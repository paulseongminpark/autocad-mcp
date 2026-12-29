using System.Text.Json;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using static AutocadMcp.Engine.Ops.ObjectReading;

namespace AutocadMcp.Engine.Ops;

public sealed partial class EntityWriter(Utf8JsonWriter w, EntityExtents? shared = null)
{
    readonly EntityExtents extents = shared ?? new();
    readonly Dictionary<ObjectId, string> layers = [];
    readonly Dictionary<ObjectId, string> linetypes = [];
    readonly Dictionary<ObjectId, string?> blocks = [];
    readonly Dictionary<ObjectId, string?> textStyles = [];
    readonly Dictionary<ObjectId, string?> dimStyles = [];
    bool? framesHidden;
    bool whole;

    public int XdataBlocks { get; private set; }
    public int XdataItems { get; private set; }
    public int HatchLoops { get; private set; }
    public int HatchVertices { get; private set; }
    public List<(Handle Owner, ObjectId Dictionary)> Extensions { get; } = [];
    public bool Multilines { get; private set; }
    public Reach Reach { get; private set; }

    public bool Write(ObjectId id, string space, string? layout = null)
    {
        using var e = id.Read<Entity>();
        if (e is not null) return Write(e, space, layout);
        Reach = default;
        return false;
    }

    public bool Write(Entity entity, string space, string? layout = null)
    {
        whole = true;
        Reach = extents.Of(entity, space == "block");
        using (w.Object())
            try
            {
                Header(entity, space, layout);
                Shape(entity, !entity.ExtensionDictionary.IsNull && Clip(entity));
                if (Reach is { Known: true, Box: { MinPoint: var low, MaxPoint: var high } }) w.Put("bbox", low.X, low.Y, low.Z, high.X, high.Y, high.Z);
            }
            catch (System.Exception e) when (e is not OpError { Code: OpError.DocumentRequired }) { whole = false; }
        return whole;
    }

    void Header(Entity e, string space, string? layout)
    {
        w.Put("handle", e.Handle).Put("dxf_name", e.GetRXClass().Name).Put("layer", Layer(e)).Put("owner_handle", e.OwnerId).Put("space", space);
        if (layout is not null) w.Put("layout", layout);
        var color = e.EntityColor;
        w.Put("color_index", e.ColorIndex).Put("color_method", color.IsByLayer ? "bylayer" : color.IsByBlock ? "byblock" : color.IsByColor ? "bycolor" : "byaci");
        if (color.IsByColor)
            using (w.Object("true_color")) w.Put("r", color.Red).Put("g", color.Green).Put("b", color.Blue);
        w.Put("linetype", Linetype(e)).Put("lineweight", (int)e.LineWeight);
        if (!e.Visible) w.Put("visible", false);
        if (Ops.Xdata.Of(e) is { Length: > 0 } data) Xdata(data);
    }

    void Xdata(TypedValue[] data)
    {
        const short App = (short)DxfCode.ExtendedDataRegAppName;
        using var _ = w.List("xdata");
        for (var i = 0; i < data.Length; XdataBlocks++)
            using (w.Object())
            {
                w.Put("app", data[i].TypeCode == App ? data[i++].Value as string ?? "" : "");
                using (w.List("rows"))
                    for (; i < data.Length && data[i].TypeCode != App; i++, XdataItems++) w.Add(data[i]);
            }
    }

    void Shape(Entity e, bool clipped)
    {
        switch (e)
        {
            case Line x: w.Put("start", x.StartPoint).Put("end", x.EndPoint); break;
            case Arc x:
                w.Put("center", x.Center).Put("radius", x.Radius).Put("start_angle", x.StartAngle).Put("end_angle", x.EndAngle).Put("normal", x.Normal);
                Plane(x.Center, x.Normal);
                break;
            case Circle x:
                w.Put("center", x.Center).Put("radius", x.Radius).Put("normal", x.Normal);
                Plane(x.Center, x.Normal);
                break;
            case Ellipse x:
                var up = x.Normal.GetNormal();
                var major = x.MajorAxis;
                w.Put("center", x.Center).Put("major_axis", (major - up * major.DotProduct(up)).GetNormal() * major.Length)
                    .Put("radius_ratio", x.RadiusRatio).Put("start_angle", x.StartAngle).Put("end_angle", x.EndAngle).Put("normal", up);
                break;
            case Spline x: Curve(x); break;
            case Table x: Grid(x); break;
            case BlockReference x: Insert(x, clipped); break;
            case AttributeDefinition x:
                Words(x).Put("tag", x.Tag).Put("prompt", x.Prompt)
                    .Put("constant", x.Constant).Put("invisible", x.Invisible).Put("verifiable", x.Verifiable).Put("preset", x.Preset);
                break;
            case AttributeReference x:
                Words(x).Put("tag", x.Tag).Put("constant", x.IsConstant).Put("invisible", x.Invisible).Put("verifiable", x.IsVerifiable).Put("preset", x.IsPreset);
                break;
            case MText x:
                w.Put("position", x.Location).Put("text", x.Contents).Put("height", x.TextHeight)
                    .Put("attachment_point", (int)x.Attachment).Put("rotation", Turned(x)).Put("normal", x.Normal).Put("width", x.Width);
                if (TextStyle(x.TextStyleId) is { Length: > 0 } style) w.Put("style", style);
                break;
            case DBText x:
                Words(x);
                break;
            case Polyline x: Vertices(x); break;
            case Polyline2d x: Vertices(x); break;
            case Polyline3d x:
                w.Put("closed", x.Closed);
                Corners<PolylineVertex3d>(x, v => v.Position);
                break;
            case PolygonMesh x:
                w.Put("m_size", x.MSize).Put("n_size", x.NSize).Put("m_closed", x.IsMClosed).Put("n_closed", x.IsNClosed);
                Corners<PolygonMeshVertex>(x, v => v.Position);
                break;
            case PolyFaceMesh x:
                Corners<PolyFaceMeshVertex>(x, v => v.Position);
                using (w.List("faces"))
                    foreach (ObjectId id in x)
                        using (var face = id.Read<FaceRecord>())
                            if (face is not null) w.Add(face.GetVertexAt(0), face.GetVertexAt(1), face.GetVertexAt(2), face.GetVertexAt(3));
                break;
            case Hatch x: Fill(x); break;
            case Wipeout x: Picture(x, "wipeout").Put("frame_on", x.HasFrame && !(framesHidden ??= x.Database.HidesWipeoutFrames())); break;
            case RasterImage x: Picture(x, "rasterimage"); break;
            case Ole2Frame:
                using (var x = (Ole2Frame)e.Clone()) Embedded(x);
                break;
            case Dimension x: Measure(x); break;
            case Leader x: w.Put("vertices", x.NumVertices, x.VertexAt).Put("has_arrow_head", x.HasArrowHead).Put("splined", x.IsSplined); break;
            case MLeader x: Notes(x); break;
            case Mline x: Strands(x); break;
            case Face x:
                Quad(x.GetVertexAt);
                using (w.List("edge_visibility"))
                    for (short i = 0; i < 4; i++) w.WriteBooleanValue(x.IsEdgeVisibleAt(i));
                break;
            case Solid x: Quad(x.GetPointAt); break;
            case Trace x: Quad(x.GetPointAt); break;
            case DBPoint x: w.Put("position", x.Position); break;
            case Ray x: w.Put("base_point", x.BasePoint).Put("unit_dir", x.UnitDir); break;
            case Xline x: w.Put("base_point", x.BasePoint).Put("unit_dir", x.UnitDir); break;
            default:
                if (e.GetRXClass().Name == "AcDbMPolygon") Polygon(e);
                break;
        }
    }

    Utf8JsonWriter Words(DBText x)
    {
        w.Put("position", x.Position).Put("text", x.TextString).Put("height", x.Height).Put("rotation", x.Rotation).Put("normal", x.Normal)
            .Put("is_default_alignment", x.IsDefaultAlignment).Put("horizontal_mode", (int)x.HorizontalMode).Put("vertical_mode", (int)x.VerticalMode);
        if (TextStyle(x.TextStyleId) is { Length: > 0 } style) w.Put("style", style);
        return x.IsDefaultAlignment ? w : w.Put("alignment_point", x.AlignmentPoint);
    }

    void Grid(Table x)
    {
        var rows = x.NumRows;
        var cols = x.NumColumns;
        w.Put("rows", rows).Put("columns", cols).Put("position", x.Position);
        var seenMerges = new HashSet<(int Top, int Left, int Bottom, int Right)>();
        using (w.List("merged_ranges"))
            for (var r = 0; r < rows; r++)
                for (var c = 0; c < cols; c++)
                {
                    (int Top, int Left, int Bottom, int Right) key;
                    bool merged;
                    try
                    {
                        merged = x.IsMergedCell(r, c, out var range);
                        if (!merged) continue;
                        key = (range.TopRow, range.LeftColumn, range.BottomRow, range.RightColumn);
                    }
                    catch (System.Exception) { continue; }
                    if (!seenMerges.Add(key)) continue;
                    using (w.Object())
                        w.Put("top_row", key.Top).Put("left_col", key.Left).Put("bottom_row", key.Bottom).Put("right_col", key.Right);
                }
        using (w.List("cells"))
            for (var r = 0; r < rows; r++)
                for (var c = 0; c < cols; c++)
                {
                    string text;
                    try { text = x.TextString(r, c) ?? ""; }
                    catch (System.Exception) { continue; }
                    using (w.Object()) w.Put("row", r).Put("col", c).Put("text", text);
                }
    }

    void Quad(Func<short, Point3d> corner)
    {
        for (short i = 0; i < 4; i++) w.Put($"p{i}", corner(i));
    }

    void Corners<T>(System.Collections.IEnumerable members, Func<T, Point3d> at) where T : DBObject
    {
        using (w.List("vertices"))
            foreach (ObjectId id in members)
                using (var v = id.Read<T>())
                    if (v is not null) w.Add(at(v));
    }

    void Curve(Spline x)
    {
        w.Put("degree", x.Degree).Put("closed", x.Closed);
        using (w.List("fit_points"))
            for (var i = 0; i < x.NumFitPoints; i++)
                if (Ask(() => x.GetFitPointAt(i), out var p)) w.Add(p); else whole = false;
        if (!Ask(() => x.NurbsData, out var nurbs)) return;
        var control = nurbs.GetControlPoints();
        var knots = nurbs.GetKnots();
        w.Put("spline_control_points", control.Count, i => control[i]).Put("spline_knots", knots.Count, i => knots[i]);
    }

    void Vertices(Polyline x)
    {
        var count = x.NumberOfVertices;
        w.Put("vertex_count", count).Put("closed", x.Closed).Put("normal", x.Normal).Put("elevation", x.Elevation);
        Plane(x.Elevation, x.Normal);
        var wide = x.HasWidth;
        if (wide && Ask(() => x.ConstantWidth, out var width) && width != 0) w.Put("const_width", width);
        using (w.List("vertices"))
            for (var i = 0; i < count; i++)
                using (w.Object())
                {
                    w.Put("point", x.GetPoint3dAt(i)).Put("bulge", x.GetBulgeAt(i));
                    if (wide && (x.GetStartWidthAt(i), x.GetEndWidthAt(i)) is var (start, end) and not (0, 0)) w.Put("start_width", start).Put("end_width", end);
                }
    }

    void Vertices(Polyline2d x)
    {
        w.Put("closed", x.Closed).Put("elevation", x.Elevation).Put("normal", x.Normal).Put("default_start_width", x.DefaultStartWidth).Put("default_end_width", x.DefaultEndWidth);
        Plane(x.Elevation, x.Normal, $"k2d{x.PolyType}");
        var count = 0;
        using (w.List("vertices"))
            foreach (ObjectId id in x)
            {
                count++;
                using var v = Need<Vertex2d>(id);
                if (v is null) continue;
                using var _ = w.Object();
                w.Put("point", x.VertexPosition(v)).Put("bulge", v.Bulge).Put("start_width", v.StartWidth).Put("end_width", v.EndWidth);
                if (Added(v.VertexType) is { } type) w.Put("vertex_type", type);
            }
        w.Put("vertex_count", count);

        static string? Added(Vertex2dType type) => type switch
        {
            Vertex2dType.SplineControlVertex => "spline_control",
            Vertex2dType.SplineFitVertex => "spline_fit",
            Vertex2dType.CurveFitVertex => "curve_fit",
            _ => null
        };
    }

    Utf8JsonWriter Picture(RasterImage x, string kind)
    {
        var frame = x.Orientation;
        var clip = x.GetClipBoundary();
        using var source = x.ImageDefId.Read<RasterImageDef>();
        return w.Put("kind", kind).Put("origin", frame.Origin).Put("u_vector", frame.Xaxis).Put("v_vector", frame.Yaxis).Put("image_size", x.ImageSize(false))
            .Put("clip_boundary_type", (int)x.ClipBoundaryType).Put("clip_boundary", clip.Count, i => clip[i]).Put("source_file_name", source?.SourceFileName ?? "");
    }

    void Strands(Mline x)
    {
        Multilines = true;
        w.Put("vertices", x.NumberOfVertices, x.VertexAt).Put("closed", x.IsClosed).Put("style_scale", x.Scale).Put("justification", (int)x.Justification)
            .Put("normal", x.Normal).Put("start_caps", !x.SupressStartCaps).Put("end_caps", !x.SupressEndCaps);
        using var style = x.Style.Read<MlineStyle>();
        if (style is not null) w.Put("style", style.Name);
        if (!AutocadMcp.Engine.Ops.Multilines.Redrawable(x)) w.Put("redrawable", false);
    }

    void Embedded(Ole2Frame x)
    {
        var box = x.Position3d;
        using (w.List("frame_corners")) { w.Add(box.UpperLeft); w.Add(box.UpperRight); w.Add(box.LowerLeft); w.Add(box.LowerRight); }
        w.Put("ole_type", (int)x.Type).Put("ole_version", 2);
        foreach (var part in (string[])["b64", "sha256", "bytes"]) w.WriteNull($"ole_data_{part}");
        w.Put("ole_data_unavailable_reason", "ObjectARX 2027 AcDbOle2Frame has no public getCompoundDocument accessor");
    }

    void Measure(Dimension e)
    {
        w.Put("position", e.TextPosition).Put("text", e.DimensionText);
        if (DimStyle(e.DimensionStyle) is { Length: > 0 } style) w.Put("style", style);
        switch (e)
        {
            case RotatedDimension x:
                w.Put("xline1_point", x.XLine1Point).Put("xline2_point", x.XLine2Point).Put("dim_line_point", x.DimLinePoint).Put("rotation", x.Rotation);
                break;
            case AlignedDimension x: w.Put("xline1_point", x.XLine1Point).Put("xline2_point", x.XLine2Point).Put("dim_line_point", x.DimLinePoint); break;
            case RadialDimension x: w.Put("center", x.Center).Put("chord_point", x.ChordPoint).Put("leader_length", x.LeaderLength); break;
            case DiametricDimension x: w.Put("chord_point", x.ChordPoint).Put("far_chord_point", x.FarChordPoint).Put("leader_length", x.LeaderLength); break;
            case OrdinateDimension x:
                w.Put("defining_point", x.DefiningPoint).Put("leader_end_point", x.LeaderEndPoint).Put("use_x_axis", x.UsingXAxis).Put("origin", x.Origin);
                break;
            case ArcDimension x: Angle(x.CenterPoint, x.XLine1Point, x.XLine2Point, x.ArcPoint); break;
            case Point3AngularDimension x: Angle(x.CenterPoint, x.XLine1Point, x.XLine2Point, x.ArcPoint); break;
            case LineAngularDimension2 x:
                w.Put("xline1_start", x.XLine1Start).Put("xline1_end", x.XLine1End).Put("xline2_start", x.XLine2Start).Put("xline2_end", x.XLine2End).Put("arc_point", x.ArcPoint);
                break;
            case RadialDimensionLarge x:
                w.Put("center", x.Center).Put("chord_point", x.ChordPoint).Put("override_center", x.OverrideCenter).Put("jog_point", x.JogPoint).Put("jog_angle", x.JogAngle);
                break;
            default: return;
        }
        if (Measured(e, out var measured)) w.Put("measurement", measured);
        if (!e.DimBlockId.IsNull) w.Put("dim_block_handle", e.DimBlockId).Put("dim_block_name", Block(e.DimBlockId) ?? "");

        void Angle(Point3d center, Point3d first, Point3d second, Point3d arc) =>
            w.Put("center", center).Put("xline1_point", first).Put("xline2_point", second).Put("arc_point", arc);
    }

    static double Turned(MText e)
    {
        var along = e.Direction.TransformBy(Matrix3d.WorldToPlane(e.Normal));
        var (whatever_the_ucs, in_the_ucs) = (new Vector2d(along.X, along.Y).Angle, e.Rotation);
        return Math.Abs(Math.IEEERemainder(whatever_the_ucs - in_the_ucs, Math.Tau)) < 1e-9 ? in_the_ucs : whatever_the_ucs;
    }

    static bool Measured(Dimension e, out double value)
    {
        if (Ask(() => e.Measurement, out value)) return true;
        using var never_drawn = (Dimension)e.Clone();
        return Ask(() => never_drawn.Measurement, out value);
    }

    void Notes(MLeader x)
    {
        var leaders = x.GetLeaderIndexes().Cast<int>().Select(leader => x.GetLeaderLineIndexes(leader).Cast<int>().Select(Corners).ToArray()).ToArray();
        var drawn = Drawn(x);
        using (w.List("vertices"))
            foreach (var p in leaders.SelectMany(lines => lines).SelectMany(line => line)) w.Add(p);
        using (w.List("leaders"))
            foreach (var lines in leaders)
                using (w.Object())
                {
                    if (drawn.OfType<Line>().FirstOrDefault(l => lines.Any(line => line.Count > 0 && line[^1].IsEqualTo(l.StartPoint))) is { } landing) w.Put("landing", landing.Delta);
                    using (w.List("lines"))
                        foreach (var line in lines)
                            using (w.List())
                                foreach (var p in line) w.Add(p);
                }
        using (w.Object("content")) Content(x, drawn.OfType<BlockReference>().FirstOrDefault());
        foreach (var part in drawn) part.Dispose();
        if (x.ContentType != ContentType.MTextContent) return;
        using var text = x.MText;
        w.Put("text", text.Contents).Put("height", text.TextHeight);

        List<Point3d> Corners(int line)
        {
            var corners = new List<Point3d>();
            for (var i = 0; i < x.VerticesCount(line); i++)
                if (Ask(() => x.GetVertex(line, i), out var p)) corners.Add(p);
            return corners;
        }
    }

    static DBObject[] Drawn(Entity x)
    {
        var parts = new DBObjectCollection();
        Ask(() => { x.Explode(parts); return parts; }, out _);
        return [.. parts.Cast<DBObject>()];
    }

    void Content(MLeader x, BlockReference? drawn)
    {
        switch (x.ContentType)
        {
            case ContentType.MTextContent:
                using (var text = x.MText)
                    w.Put("type", "text").Put("position", text.Location).Put("rotation", Turned(text)).Put("attachment_point", (int)text.Attachment).Put("width", text.Width);
                break;
            case ContentType.BlockContent:
                w.Put("type", "block").Put("block_name", Block(x.BlockContentId) ?? "").Put("position", x.BlockPosition).Put("rotation", x.BlockRotation);
                if (drawn is not null) w.Put("scale", drawn.ScaleFactors.X, drawn.ScaleFactors.Y, drawn.ScaleFactors.Z);
                using (w.List("attributes"))
                {
                    using var block = x.BlockContentId.Read<BlockTableRecord>();
                    foreach (var id in block?.Cast<ObjectId>() ?? [])
                        using (var definition = id.Read<AttributeDefinition>())
                        {
                            if (definition is null || definition.Constant) continue;
                            using var value = x.GetBlockAttribute(id);
                            using (w.Object()) w.Put("tag", definition.Tag).Put("value", value.TextString);
                        }
                }
                break;
            case ContentType.ToleranceContent: w.Put("type", "tolerance"); break;
            default: w.Put("type", "none"); break;
        }
    }

    void Plane(double elevation, Vector3d normal, string? legacy = null)
    {
        var origin = new Point3d(0, 0, elevation);
        Plane(Upright(normal) && double.IsFinite(elevation) ? origin.TransformBy(Matrix3d.PlaneToWorld(normal.GetNormal())) : origin, normal, legacy);
    }

    void Plane(Point3d origin, Vector3d normal, string? legacy = null)
    {
        w.Put("coordinates_frame", "immediate_owner").Put("legacy_polyline_type", legacy);
        if (!Upright(normal) || !double.IsFinite(origin.X + origin.Y + origin.Z)) { w.WriteNull("plane_basis_owner"); return; }
        var up = normal.GetNormal();
        var toOwner = Matrix3d.PlaneToWorld(up);
        using (w.Object("plane_basis_owner"))
            w.Put("origin", origin).Put("x_axis", Vector3d.XAxis.TransformBy(toOwner).GetNormal()).Put("y_axis", Vector3d.YAxis.TransformBy(toOwner).GetNormal()).Put("normal", up)
                .Put("handedness", "x_cross_y_equals_normal").Put("positive_angle", "x_toward_y_radians");
    }

    static bool Upright(Vector3d normal) => double.IsFinite(normal.X + normal.Y + normal.Z) && !normal.IsZeroLength();

    string Layer(Entity e) => layers.TryGetValue(e.LayerId, out var name) ? name : layers[e.LayerId] = e.Layer;

    string Linetype(Entity e) => linetypes.TryGetValue(e.LinetypeId, out var name) ? name : linetypes[e.LinetypeId] = e.Linetype;

    string? Block(ObjectId id)
    {
        if (blocks.TryGetValue(id, out var name)) return name;
        using var block = id.Read<BlockTableRecord>();
        return blocks[id] = block?.Name;
    }

    string? TextStyle(ObjectId id)
    {
        if (id.IsNull) return null;
        if (textStyles.TryGetValue(id, out var name)) return name;
        using var style = id.Read<TextStyleTableRecord>();
        return textStyles[id] = style?.Name;
    }

    string? DimStyle(ObjectId id)
    {
        if (id.IsNull) return null;
        if (dimStyles.TryGetValue(id, out var name)) return name;
        using var style = id.Read<DimStyleTableRecord>();
        return dimStyles[id] = style?.Name;
    }

    T? Need<T>(ObjectId id) where T : DBObject
    {
        var found = id.Read<T>();
        whole &= found is not null;
        return found;
    }
}
