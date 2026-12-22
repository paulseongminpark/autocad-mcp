using System.Reflection;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using static AutocadMcp.Engine.Ops.ObjectReading;

namespace AutocadMcp.Engine.Ops;

public sealed partial class EntityWriter
{
    void Fill(Hatch x)
    {
        var gradient = x.IsGradient;
        w.Put("pattern_name", x.PatternName).Put("pattern_type", (int)x.PatternType).Put("pattern_angle", x.PatternAngle).Put("pattern_scale", x.PatternScale)
            .Put("pattern_origin", x.Origin).Put("pattern_double", x.PatternDouble).Put("hatch_style", (int)x.HatchStyle)
            .Put("is_solid_fill", x.IsSolidFill).Put("is_associative", x.Associative).Put("is_gradient", gradient).Put("elevation", x.Elevation).Put("normal", x.Normal);
        if (x.Associative) Sources(x);
        var read = 0;
        using (w.List("loops"))
            for (var i = 0; i < x.NumberOfLoops; i++)
                if (Loop(x, i)) read++;
        w.Put("loop_count", read);
        HatchLoops += read;
        if (gradient) w.Put("gradient_name", x.GradientName).Put("gradient_type", (int)x.GradientType).Put("gradient_angle", x.GradientAngle);
        else if (!x.IsSolidFill && x.NumberOfPatternDefinitions > 0) Pattern(x);
    }

    void Sources(Hatch x)
    {
        var loops = Enumerable.Range(0, x.NumberOfLoops).Select(i => Ask(() => x.GetAssociatedObjectIdsAt(i), out var ids) ? ids.Cast<ObjectId>().ToArray() : []).ToArray();
        if (loops.All(l => l.Length == 0)) return;
        using (w.List("assoc_source_handles"))
            foreach (var loop in loops)
                using (w.List())
                    foreach (var id in loop) w.Add(id.Handle);
    }

    bool Loop(Hatch x, int index)
    {
        var kind = x.LoopTypeAt(index);
        var ok = Ask(() => x.GetLoopAt(index), out var loop);
        using var _ = w.Object();
        w.Put("index", index).Put("loop_type", (int)kind).Put("closed", !kind.HasFlag(HatchLoopTypes.NotClosed)).Put("status", ok ? "ok" : "unavailable");
        using (w.List(kind.HasFlag(HatchLoopTypes.Polyline) ? "vertices" : "edges"))
            if (ok && loop.IsPolyline)
                foreach (BulgeVertex v in loop.Polyline) Bulge(v, x.Elevation);
            else if (ok)
                foreach (Curve2d edge in loop.Curves) Edge(edge, x.Normal);
        return ok;
    }

    void Bulge(BulgeVertex v, double elevation)
    {
        HatchVertices++;
        using (w.Object()) w.Put("point", v.Vertex.X, v.Vertex.Y, elevation).Put("bulge", v.Bulge);
    }

    void Edge(Curve2d edge, Vector3d normal)
    {
        HatchVertices++;
        using var _ = w.Object();
        switch (edge)
        {
            case LineSegment2d x: w.Put("type", "line").Put("start", x.StartPoint).Put("end", x.EndPoint); break;
            case CircularArc2d x:
                w.Put("type", "arc").Put("center", x.Center).Put("radius", x.Radius);
                Sweep(x.StartAngle, x.EndAngle, x.IsClockWise, Vector2d.XAxis, Vector2d.YAxis, normal);
                break;
            case EllipticalArc2d x:
                w.Put("type", "ellipse").Put("center", x.Center).Put("major", x.MajorAxis * x.MajorRadius).Put("ratio", x.MajorRadius == 0 ? 0 : x.MinorRadius / x.MajorRadius);
                Sweep(x.StartAngle, x.EndAngle, x.IsClockWise, x.MajorAxis, x.MinorAxis, normal);
                break;
            case NurbCurve2d x:
                var d = x.DefinitionData;
                w.Put("type", "spline").Put("degree", d.Degree).Put("rational", d.Rational).Put("control", d.ControlPoints.Count, i => d.ControlPoints[i])
                    .Put("knots", d.Knots.Count, i => d.Knots[i]).Put("weights", d.Weights.Count, i => d.Weights[i]);
                break;
            default: w.Put("type", $"unsupported_{edge.GetType().Name}"); break;
        }
    }

    void Sweep(double start, double end, bool clockwise, Vector2d x, Vector2d y, Vector3d normal)
    {
        var toWorld = Matrix3d.PlaneToWorld(normal.GetNormal());
        w.Put("start_angle", start).Put("end_angle", end).Put("ccw", !clockwise).Put("extrusion", normal)
            .Put("start_angle_wcs_deg", Degrees(start)).Put("end_angle_wcs_deg", Degrees(end));

        double Degrees(double angle)
        {
            var flat = x * Math.Cos(angle) + y * Math.Sin(angle);
            var world = new Vector3d(flat.X, flat.Y, 0).TransformBy(toWorld);
            var degrees = double.RadiansToDegrees(Math.Atan2(world.Y, world.X));
            return degrees < 0 ? degrees + 360 : degrees;
        }
    }

    void Pattern(Hatch x)
    {
        using var _ = w.List("pattern_definitions");
        for (var i = 0; i < x.NumberOfPatternDefinitions; i++)
            if (Ask(() => x.GetPatternDefinitionAt(i), out var d))
                using (w.Object())
                {
                    var dashes = d.GetDashes();
                    w.Put("angle", d.Angle).Put("base", d.BaseX, d.BaseY).Put("offset", d.OffsetX, d.OffsetY).Put("dashes", dashes.Count, n => dashes[n]);
                }
    }

    static readonly Lazy<Type> polygon = new(() => Assembly.Load("AcMPolygonMGD").GetType("Autodesk.AutoCAD.DatabaseServices.MPolygon", true)!);

    void Polygon(Entity e)
    {
        dynamic x = DisposableWrapper.Create(polygon.Value, e.UnmanagedObject, false);
        double elevation = x.Elevation;
        int count = x.NumMPolygonLoops;
        w.Put("kind", "mpolygon").Put("pattern_name", (string)x.PatternName).Put("elevation", elevation).Put("normal", (Vector3d)x.Normal).Put("loop_count", count);
        using var _ = w.List("loops");
        for (var i = 0; i < count; i++)
            using (w.Object())
            {
                w.Put("index", i);
                using (w.List("vertices"))
                    foreach (BulgeVertex v in x.GetMPolygonLoopAt(i))
                        using (w.Object()) w.Put("point", v.Vertex.X, v.Vertex.Y, elevation).Put("bulge", v.Bulge);
            }
    }
}
