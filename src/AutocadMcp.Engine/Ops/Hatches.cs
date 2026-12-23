using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using RXClass = Autodesk.AutoCAD.Runtime.RXClass;
using RXObject = Autodesk.AutoCAD.Runtime.RXObject;

namespace AutocadMcp.Engine.Ops;

sealed record HatchVertex(Point2d Point, double Bulge = 0);

sealed record HatchEdge(string Type, Point2d? Start = null, Point2d? End = null, Point2d? Center = null, double Radius = 0, Vector2d? Major = null, double Ratio = 0, double? StartAngle = null, double? EndAngle = null, bool? Ccw = null,
    int Degree = 0, bool? Rational = null, Point2d[]? Control = null, double[]? Knots = null, double[]? Weights = null)
{
    public (Curve2d Curve, HatchEdgeType Type) Build() => Type switch
    {
        "line" when Start is { } a && End is { } b => (new LineSegment2d(a, b), HatchEdgeType.Line),
        "arc" when Center is { } c && Radius > 0 && StartAngle is { } from && EndAngle is { } to && Ccw is { } turns => (new CircularArc2d(c, Radius, from, to, Vector2d.XAxis, !turns), HatchEdgeType.CircularArc),
        "ellipse" when Center is { } c && Major is { Length: > 0 } major && Ratio > 0 && StartAngle is { } from && EndAngle is { } to && Ccw is { } turns =>
            (new EllipticalArc2d(c, major.GetNormal(), turns ? major.GetNormal().GetPerpendicularVector() : -major.GetNormal().GetPerpendicularVector(), major.Length, major.Length * Ratio, from, to), HatchEdgeType.EllipticalArc),
        "spline" when Degree > 0 && Control is { Length: > 0 } control && Knots is { Length: > 0 } && Rational is { } weighted && (!weighted || Weights?.Length == control.Length) => (Nurbs(control, weighted), HatchEdgeType.Spline),
        _ => throw new OpError("HATCH_EDGE_LOOP_MALFORMED", $"edge of type '{Type}' is incomplete or unknown")
    };

    NurbCurve2d Nurbs(Point2d[] control, bool weighted)
    {
        var knots = new KnotCollection();
        foreach (var knot in Knots!) knots.Add(knot);
        return weighted ? new(Degree, knots, new(control), new(Weights!), false) : new(Degree, knots, new(control), false);
    }
}

sealed record HatchBoundary(HatchLoopTypes? LoopType = null, HatchVertex[]? Vertices = null, HatchEdge[]? Edges = null)
{
    public void AppendTo(Hatch hatch)
    {
        if (LoopType is not { } type || Vertices is not { Length: > 1 } && Edges is null) throw new OpError("MISSING_ARG", "each loop needs loop_type and vertices or edges");
        if (Vertices is { Length: > 1 }) hatch.AppendLoop(type, new Point2dCollection([.. Vertices.Select(v => v.Point)]), new DoubleCollection([.. Vertices.Select(v => v.Bulge)]));
        else
        {
            if (Edges!.Length == 0) throw new OpError("HATCH_EDGE_LOOP_MALFORMED", "edges is empty");
            using var curves = new Curve2dCollection();
            var types = new IntegerCollection();
            foreach (var (curve, kind) in Edges.Select(e => e.Build()))
            {
                curves.Add(curve);
                types.Add((int)kind);
            }
            hatch.AppendLoop(type, curves, types);
        }
    }
}

sealed record HatchContent(string PatternName = "", string PatternPatPath = "", HatchPatternType PatternType = HatchPatternType.PreDefined, double PatternAngle = 0, double PatternScale = 1, bool PatternDouble = false, Point2d? PatternOrigin = null,
    bool IsSolidFill = false, bool IsGradient = false, bool IsAssociative = false, HatchStyle HatchStyle = HatchStyle.Normal, Vector3d? Normal = null, double Elevation = 0, HatchBoundary[]? Loops = null,
    int LoopCount = 0, System.Text.Json.JsonElement PatternDefinitions = default) : Content
{
    public override ObjectId Append(Job job, string layer, BlockTableRecord block)
    {
        var id = base.Append(job, layer, block);
        if (IsAssociative) job.Open<Hatch>(id, true).Associative = true;
        return id;
    }

    protected override Entity Build(Job job)
    {
        if (IsGradient) throw new OpError("INVALID_INPUT", "gradient hatches are not supported");
        if (PatternName.Length == 0) throw Missing("hatch needs pattern_name");
        var hatch = new Hatch();
        hatch.SetDatabaseDefaults(job.Db);
        hatch.Normal = Normal ?? Vector3d.ZAxis;
        hatch.Elevation = Elevation;
        using var own = Own();
        if (own is null) hatch.SetHatchPattern(IsSolidFill ? HatchPatternType.PreDefined : PatternType, IsSolidFill ? "SOLID" : PatternName);
        else Tables.Coded("HATCH_CUSTOM_PAT_UNRESOLVED", () => own.Set(hatch));
        if (!IsSolidFill)
        {
            hatch.PatternAngle = PatternAngle;
            hatch.PatternScale = PatternScale;
            hatch.PatternDouble = PatternDouble;
            if (PatternOrigin is { } origin) hatch.Origin = origin;
        }
        hatch.HatchStyle = HatchStyle;
        if (Loops is not { Length: > 0 }) throw Missing("hatch needs loops");
        foreach (var loop in Loops) loop.AppendTo(hatch);
        hatch.EvaluateHatch(false);
        own?.Name(hatch);
        return hatch;
    }

    LentPattern? Own()
    {
        if (IsSolidFill || PatternPatPath.Length == 0) return null;
        if (!File.Exists(PatternPatPath)) throw new OpError("HATCH_CUSTOM_PAT_UNRESOLVED", $"{PatternPatPath} does not exist");
        var rows = LentPattern.Rows(PatternPatPath, PatternName) ?? throw new OpError("HATCH_CUSTOM_PAT_UNRESOLVED", $"{PatternPatPath} has no pattern {PatternName}");
        return rows.Length > 0 ? new(PatternName, rows) : throw new OpError("HATCH_CUSTOM_PAT_EMPTY", $"{PatternPatPath} has no lines for {PatternName}");
    }
}

static class Hatches
{
    static readonly RXClass Filled = RXObject.GetClass(typeof(Hatch)), Drawn = RXObject.GetClass(typeof(Entity));

    [Op("write.block.relink_hatch_assoc", "Tie the loops of a hatch to the entities they came from, so that it follows them", Writes = true)]
    static object Relink(Job job, string hatchHandle, string[][] loopsSourceHandles)
    {
        var target = job.Id(hatchHandle, "ASSOC_RELINK_HATCH_NOT_FOUND");
        if (!target.ObjectClass.IsDerivedFrom(Filled)) throw new OpError("ASSOC_RELINK_NOT_A_HATCH", $"{hatchHandle} is {target.ObjectClass.Name}");
        var (loops, near, old) = Tables.Coded("ASSOC_RELINK_HATCH_OPEN_FAILED", () => Tied(target));
        if (loopsSourceHandles.Length != loops) throw new OpError(loopsSourceHandles.Length == 0 ? "MISSING_ARG" : "ASSOC_RELINK_LOOP_MISMATCH", $"the hatch has {loops} loops, loops_source_handles has {loopsSourceHandles.Length}");
        var given = loopsSourceHandles.Select(loop => loop.Select(Source).ToArray()).ToArray();
        var linked = given.SelectMany(ids => ids).ToArray();
        var sources = given.Select((ids, i) => ids.Length > 0 ? ids : old?[i] ?? []).ToArray();
        var faces = given.Index().Where(loop => Boundary.LiesBetween(loop.Item, near)).Select(loop => loop.Index).ToArray();
        using var before = Copy(target);
        Tables.Coded("ASSOC_RELINK_SOURCE_OPEN_FAILED", () => HatchTies.Tie(target, sources, false, faces));
        HatchTies.Change(target, KeepInside);
        if (linked.Length > 0 && !Boundary.RunsAlong(target, given))
        {
            job.Followers?.LeaveToUs();
            HatchTrace.Follow(new Astray(target, linked[0], hatch => hatch.NumberOfLoops == loops));
            HatchTies.Change(target, KeepInside);
        }
        if (HatchTies.Sources(target) is null)
        {
            HatchTies.Change(target, hatch => HatchTies.Restore(hatch, before));
            if (old is not null) HatchTies.Tie(target, old);
            throw new OpError("ASSOC_RELINK_INSERT_LOOP_FAILED", $"{string.Join(", ", linked.Select(id => id.Handle))} do not close a boundary");
        }
        job.Followers?.Settled(target);
        return new { relinked = true, hatch_handle = hatchHandle, loops, loops_replaced = given.Count(ids => ids.Length > 0), sources_linked = linked.Length, reactors_added = linked.Distinct().Count(), associative_after = true, errorstatus = 0 };

        ObjectId Source(string handle) => job.Id(handle, "ASSOC_RELINK_SOURCE_NOT_FOUND") is var id && id.ObjectClass.IsDerivedFrom(Drawn) ? id
            : throw new OpError("ASSOC_RELINK_INSERT_LOOP_FAILED", $"{handle} is {id.ObjectClass.Name}, which bounds nothing");

        static (int Loops, double Near, ObjectId[][]? Sources) Tied(ObjectId id)
        {
            using var tr = id.Database.TransactionManager.StartOpenCloseTransaction();
            var hatch = (Hatch)tr.GetObject(id, OpenMode.ForWrite);
            return (hatch.NumberOfLoops, Boundary.Tolerance(hatch), HatchTies.Sources(hatch));
        }

        static Hatch Copy(ObjectId id)
        {
            using var hatch = id.Read<Hatch>()!;
            return (Hatch)hatch.Clone();
        }

        static void KeepInside(Hatch hatch)
        {
            if (Sides.InsideOf(hatch) is { Length: > 0 } points) HatchTies.PlaceInside(hatch, points);
        }
    }
}
