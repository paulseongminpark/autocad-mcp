using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;

namespace AutocadMcp.Engine.Ops;

static class Contents
{
    static readonly Dictionary<string, Type> Kinds = new()
    {
        ["line"] = typeof(LineContent), ["circle"] = typeof(CircleContent), ["arc"] = typeof(ArcContent), ["text"] = typeof(TextContent), ["ellipse"] = typeof(EllipseContent),
        ["point"] = typeof(PointContent), ["spline"] = typeof(SplineContent), ["lwpolyline"] = typeof(LightPolylineContent), ["polyline"] = typeof(PolylineContent),
        ["block_reference"] = typeof(InsertContent), ["hatch"] = typeof(HatchContent), ["face3d"] = typeof(FaceContent), ["wipeout"] = typeof(WipeoutContent), ["mline"] = typeof(MlineContent)
    };

    [Op("write.block.append_entity", "Add one entity to a block definition, or to model space", Writes = true)]
    static object Append(Job job, [Description("{kind, ...}; kind is line, circle, arc, text, ellipse, point, spline, lwpolyline, polyline, block_reference, hatch, face3d, wipeout or mline, the rest are its fields")] JsonElement entity, string blockName = "", string layer = "")
    {
        var content = Parse(entity);
        if (layer.Length > 0) Tables.Coded("LAYER_FAILED", () => job.Layer(layer));
        var block = BlockDefinitions.Resolve(job, name: blockName, write: true);
        var handle = "";
        return Tables.Attempt(() => handle = content.Append(job, layer, block).Handle.ToString(), status => new
        {
            appended = status == 0,
            block_name = blockName.Length > 0 ? blockName : "*MODEL_SPACE",
            block_handle = block.Handle,
            kind = content.Kind,
            new_handle = status == 0 ? handle : null,
            layer,
            block_entity_count_after = status == 0 ? block.Cast<ObjectId>().Count() : -1,
            staged_rolled_back = false,
            errorstatus = status
        });
    }

    static Content Parse(JsonElement entity)
    {
        if (entity.ValueKind != JsonValueKind.Object) throw new OpError("MISSING_ARG", "entity must be an object {kind, ...}");
        var kind = entity.TryGetProperty("kind", out var k) && k.ValueKind == JsonValueKind.String ? k.GetString()! : "";
        if (!Kinds.TryGetValue(kind, out var type)) throw new OpError("UNSUPPORTED_KIND", $"entity.kind '{kind}' is not one of {string.Join(", ", Kinds.Keys)}");
        var given = entity.EnumerateObject().Where(p => p.Value.ValueKind != JsonValueKind.Null).ToArray();
        var known = type.GetProperties().Select(p => JsonNamingPolicy.SnakeCaseLower.ConvertName(p.Name)).ToArray();
        if (given.FirstOrDefault(p => !known.Contains(p.Name)) is { Value.ValueKind: not JsonValueKind.Undefined } stray)
            throw new OpError("INVALID_ARGUMENT", $"unknown field {stray.Name}; {kind} takes {string.Join(", ", known)}");
        try { return (Content)new JsonObject(given.Select(p => KeyValuePair.Create(p.Name, JsonSerializer.SerializeToNode(p.Value)))).Deserialize(type, Wire.Options)!; }
        catch (JsonException e) { throw new OpError("INVALID_ARGUMENT", $"entity: {e.InnerException?.Message ?? e.Message}"); }
    }
}

abstract record Content
{
    public string Kind { get; init; } = "";

    public virtual ObjectId Append(Job job, string layer, BlockTableRecord block) => job.Append(Tables.Coded("BUILD_FAILED", () => Build(job)), layer, block);

    protected abstract Entity Build(Job job);

    protected static OpError Missing(string what) => new("MISSING_ARG", what);

    protected static double Positive(double radius) => radius > 0 ? radius : throw new OpError("INVALID_INPUT", "radius must be greater than 0");
}

sealed record LineContent(Point3d Start = default, Point3d? End = null) : Content
{
    protected override Entity Build(Job job) => new Line(Start, End ?? new(1, 0, 0));
}

sealed record CircleContent(Point3d Center = default, double Radius = 1) : Content
{
    protected override Entity Build(Job job) => new Circle(Center, Vector3d.ZAxis, Positive(Radius));
}

sealed record ArcContent(Point3d Center = default, double Radius = 1, double StartAngle = 0, double EndAngle = Math.Tau) : Content
{
    protected override Entity Build(Job job) => new Arc(Center, Positive(Radius), StartAngle, EndAngle);
}

sealed record TextContent(Point3d Position = default, string Text = "", double Height = 2.5) : Content
{
    protected override Entity Build(Job job) => new DBText { Position = Position, TextString = Text, Height = Height };
}

sealed record EllipseContent(Point3d Center = default, Vector3d? Normal = null, Vector3d? MajorAxis = null, double RadiusRatio = 1, double StartAngle = 0, double EndAngle = Math.Tau) : Content
{
    protected override Entity Build(Job job) => new Ellipse(Center, Normal ?? Vector3d.ZAxis, MajorAxis ?? Vector3d.XAxis, RadiusRatio, StartAngle, EndAngle);
}

sealed record PointContent(Point3d Position = default) : Content
{
    protected override Entity Build(Job job) => new DBPoint(Position);
}

sealed record FaceContent(Point3d? P0 = null, Point3d? P1 = null, Point3d? P2 = null, Point3d? P3 = null, bool[]? EdgeVisibility = null) : Content
{
    protected override Entity Build(Job job) => (P0, P1, P2, P3, EdgeVisibility) is ({ } a, { } b, { } c, { } d, [var ab, var bc, var cd, var da]) ? new Face(a, b, c, d, ab, bc, cd, da)
        : throw Missing("face3d needs p0, p1, p2, p3 and edge_visibility with 4 flags");
}

sealed record SplineContent(Point3d[]? FitPoints = null, Point3d[]? ControlPoints = null, double[]? Knots = null, double[]? SplineKnots = null, double[]? Weights = null, int Degree = 3, bool Closed = false) : Content
{
    protected override Entity Build(Job job)
    {
        var degree = Degree < 1 ? 3 : Degree;
        var knots = Knots is { Length: > 0 } ? Knots : SplineKnots;
        if (ControlPoints is { Length: > 0 } control && knots is { Length: > 0 })
        {
            if (Weights is { Length: > 0 } && Weights.Length != control.Length) throw new OpError("INVALID_INPUT", "weights must be as many as control_points");
            var curve = new Spline(degree, Weights is { Length: > 0 }, Closed, false, new(control), new(knots), new(Weights ?? []), 0, 0);
            return curve.IsNull ? throw new OpError("BUILD_FAILED", $"{control.Length} control_points of degree {degree} do not fit {knots.Length} knots") : curve;
        }
        if (FitPoints is not { Length: > 1 }) throw Missing(ControlPoints is { Length: > 0 } ? "control_points need knots" : "spline needs at least 2 fit_points, or control_points with knots");
        return Closed ? new Spline(new(FitPoints), true, KnotParameterizationEnum.Uniform, degree, 0) : new Spline(new(FitPoints), degree + 1, 0);
    }
}

sealed record LightPolylineContent(Vertex[]? Points = null, bool Closed = false, double? ConstWidth = null, double Elevation = 0) : Content
{
    protected override Entity Build(Job job)
    {
        if (Points is not { Length: > 1 }) throw Missing("lwpolyline needs at least 2 points");
        var line = new Polyline();
        foreach (var (i, p) in Points.Index()) line.AddVertexAt(i, p.Flat, p.Bulge, p.StartWidth, p.EndWidth);
        line.Closed = Closed;
        if (ConstWidth is { } width) line.ConstantWidth = width;
        line.Elevation = Elevation;
        return line;
    }
}

sealed record PolylineContent(string Class = "", Vertex[]? Points = null, bool Closed = false, double Elevation = 0, double DefaultStartWidth = 0, double DefaultEndWidth = 0) : Content
{
    public override ObjectId Append(Job job, string layer, BlockTableRecord block)
    {
        var id = base.Append(job, layer, block);
        if (job.Open<Entity>(id) is Polyline2d line)
            foreach (var (vertex, p) in line.Cast<ObjectId>().Select(v => job.Open<Vertex2d>(v, true)).Zip(Points!)) (vertex.StartWidth, vertex.EndWidth) = (p.StartWidth, p.EndWidth);
        return id;
    }

    protected override Entity Build(Job job)
    {
        if (Class is not ("AcDb2dPolyline" or "AcDb3dPolyline")) throw new OpError("INVALID_INPUT", "polyline needs class AcDb2dPolyline or AcDb3dPolyline");
        if (Points is not { Length: > 1 }) throw Missing("polyline needs at least 2 points");
        return Class == "AcDb3dPolyline" ? new Polyline3d(Poly3dType.SimplePoly, new([.. Points.Select(p => p.Point)]), Closed)
            : new Polyline2d(Poly2dType.SimplePoly, new([.. Points.Select(p => new Point3d(p.X, p.Y, Elevation))]), Elevation, Closed, DefaultStartWidth, DefaultEndWidth, new([.. Points.Select(p => p.Bulge)]));
    }
}

sealed record InsertContent(string BlockName = "", Point3d Position = default, JsonElement Scale = default, double Rotation = 0) : Content
{
    protected override Entity Build(Job job)
    {
        if (BlockName.Length == 0) throw Missing("block_reference needs block_name");
        return new BlockReference(Position, BlockDefinitions.Resolve(job, name: BlockName).ObjectId) { ScaleFactors = Factors(), Rotation = Rotation };
    }

    Scale3d Factors()
    {
        if (Scale.ValueKind == JsonValueKind.Undefined) return new(1);
        if (Scale.ValueKind == JsonValueKind.Number) return new(Wire.Number(Scale));
        if (Scale.ValueKind == JsonValueKind.Object) return new(Axis("x"), Axis("y"), Axis("z"));
        var all = Scale.Deserialize<Vector3d>(Wire.Options);
        return new(all.X, all.Y, all.Z);
    }

    double Axis(string name) => Scale.TryGetProperty(name, out var value) ? Wire.Number(value) : 1;
}

sealed record WipeoutContent(Point3d Origin = default, Vector3d? UVector = null, Vector3d? VVector = null, Point2d[]? ClipBoundary = null, ClipBoundaryType ClipBoundaryType = ClipBoundaryType.Poly) : Content
{
    const string Definition = "AUTOCAD_MCP_WIPEOUT_DEF";

    protected override Entity Build(Job job)
    {
        var rectangle = ClipBoundaryType == ClipBoundaryType.Rectangle;
        if (ClipBoundary is null || ClipBoundary.Length < (rectangle ? 2 : 3)) throw Missing("wipeout needs a clip_boundary of 2 corners for a rectangle, or at least 3 points");
        Tables.Coded("WIPEOUT_MODULE_UNAVAILABLE", () => SystemObjects.DynamicLinker.LoadModule(Libraries.Image, false, false));
        var cover = new Wipeout();
        cover.SetDatabaseDefaults(job.Db);
        cover.ImageDefId = Tables.Coded("WIPEOUT_DEF_FAILED", () => ImageDefinition(job));
        cover.Orientation = new(Origin, UVector ?? Vector3d.XAxis, VVector ?? Vector3d.YAxis);
        Tables.Coded("WIPEOUT_CLIP_FAILED", () => cover.SetClipBoundary(ClipBoundaryType, new(rectangle || ClipBoundary[0] == ClipBoundary[^1] ? ClipBoundary : [.. ClipBoundary, ClipBoundary[0]])));
        return cover;
    }

    static ObjectId ImageDefinition(Job job)
    {
        var images = Entry(job, job.Open<DBDictionary>(job.Db.NamedObjectsDictionaryId), "ACAD_IMAGE_DICT", () => new DBDictionary());
        return Entry(job, images, Definition, () => new RasterImageDef()).ObjectId;
    }

    static T Entry<T>(Job job, DBDictionary owner, string key, Func<T> make) where T : DBObject
    {
        if (owner.Contains(key)) return job.Open<T>(owner.GetAt(key));
        owner.UpgradeOpen();
        var made = make();
        owner.SetAt(key, made);
        job.Tr.AddNewlyCreatedDBObject(made, true);
        return made;
    }
}
