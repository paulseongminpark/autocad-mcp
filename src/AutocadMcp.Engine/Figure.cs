using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using AutocadMcp.Engine.Ops;

namespace AutocadMcp.Engine;

sealed class Figure(Curve3d[] pieces, Point3d[] marks, string rest = "")
{
    (Vector3d Normal, Matrix3d Plane, Nearby Pieces)? seen;

    public Curve3d[] Pieces => pieces;
    public Point3d[] Marks => marks;
    public string Rest => rest;

    public static Figure? Of(ObjectId id)
    {
        using var source = id.Read<Entity>();
        return Of(source);
    }

    public static Figure? Of(DBObject? source)
    {
        switch (source)
        {
            case Line or Arc or Circle or Ellipse or Spline or Polyline or Polyline2d or Polyline3d:
                return Along(Split((Curve)source));
            case Region r:
                return Along(Outline(r));
            case DBText t:
                var along = Vector3d.XAxis.RotateBy(t.Rotation, Vector3d.ZAxis).TransformBy(Matrix3d.PlaneToWorld(t.Normal));
                var at = t.IsDefaultAlignment ? t.Position : t.AlignmentPoint;
                return new([], [at, at + along * t.Height, .. t.Justify is AttachmentPoint.BaseAlign or AttachmentPoint.BaseFit ? new[] { t.Position } : []],
                    $"{(t as AttributeDefinition)?.Tag}|{t.TextString}|{t.TextStyleId}|{t.WidthFactor}|{t.Oblique}|{t.IsMirroredInX}|{t.IsMirroredInY}");
            case MText m:
                return new([], [m.Location, m.Location + m.Direction.GetNormal() * m.ActualWidth, m.Location + m.Normal.CrossProduct(m.Direction).GetNormal() * m.ActualHeight], $"{m.Contents}|{m.TextStyleId}|{m.Attachment}");
            case BlockReference b:
                return new([], [.. new[] { Point3d.Origin, new(1, 0, 0), new(0, 1, 0), new(0, 0, 1) }.Select(p => p.TransformBy(b.BlockTransform))], $"{b.BlockTableRecord}");
            default:
                return null;
        }
    }

    static Figure? Along(Curve3d[]? pieces) => pieces is null ? null : new(pieces, [.. pieces.SelectMany(p => Enumerable.Range(0, Parts(p) + 1).Select(i => At(p, (double)i / Parts(p))))]);

    static Curve3d[]? Outline(Region region)
    {
        using var parts = new DBObjectCollection();
        try
        {
            if (!ObjectReading.Ask(() => { region.Explode(parts); return parts.Count; }, out _)) return null;
            var pieces = parts.Cast<DBObject>().Select(part => part switch { Region face => Outline(face), Curve edge => Split(edge), _ => null }).ToArray();
            return pieces.Contains(null) ? null : [.. pieces.SelectMany(p => p!)];
        }
        finally { foreach (DBObject part in parts) part.Dispose(); }
    }

    public IEnumerable<(int Piece, double Share)> At(Point3d point, Vector3d normal, double near)
    {
        foreach (var i in Around(point, normal, near))
        {
            if (On(pieces[i], point, normal, near) is not { } on) continue;
            var span = pieces[i].GetInterval();
            yield return (i, (on.Parameter - span.LowerBound) / (span.UpperBound - span.LowerBound));
        }
    }

    public bool Carries(Point3d point, Vector3d normal, double near) => Around(point, normal, near).Any(i => On(pieces[i], point, normal, near) is not null);

    IEnumerable<int> Around(Point3d point, Vector3d normal, double near)
    {
        if (seen is not { } known || known.Normal != normal)
        {
            var plane = Matrix3d.WorldToPlane(normal);
            seen = known = (normal, plane, new(pieces.Select(p => Box.Of(p, plane))));
        }
        return known.Pieces.Around(point.In(known.Plane), near);
    }

    static PointOnCurve3d? On(Curve3d piece, Point3d point, Vector3d normal, double near)
    {
        var level = point + normal * (piece.StartPoint - point).DotProduct(normal);
        return Found(() => piece.GetClosestPointTo(level)) ?? Found(() => piece.GetProjectedClosestPointTo(point, normal));

        PointOnCurve3d? Found(Func<PointOnCurve3d> nearest)
        {
            if (!ObjectReading.Ask(nearest, out var on)) return null;
            var away = on.Point - point;
            return (away - normal * away.DotProduct(normal)).Length <= near ? on : null;
        }
    }

    static Curve3d[]? Split(Curve curve)
    {
        if (!ObjectReading.Ask(curve.GetGeCurve, out var whole)) return null;
        if (whole is not CompositeCurve3d several) return [whole];
        using (several) return [.. several.GetCurves().Select(piece => (Curve3d)piece.Clone())];
    }

    public static Point3d At(Curve3d piece, double share) => piece.EvaluatePoint(Parameter(piece, share));

    public static Vector3d Way(Curve3d piece, double share) => PointOnCurve3d.GetDerivative(1, piece, Parameter(piece, share));

    static double Parameter(Curve3d piece, double share)
    {
        var span = piece.GetInterval();
        return span.LowerBound + (span.UpperBound - span.LowerBound) * share;
    }

    static int Parts(Curve3d piece) => piece switch { LineSegment3d => 1, NurbCurve3d n => 2 * n.NumberOfControlPoints, _ => 4 };
}
