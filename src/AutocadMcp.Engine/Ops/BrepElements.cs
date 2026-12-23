using System.Collections;
using Autodesk.AutoCAD.BoundaryRepresentation;
using Autodesk.AutoCAD.Geometry;

namespace AutocadMcp.Engine.Ops;

using Vertex = Autodesk.AutoCAD.BoundaryRepresentation.Vertex;

static class BrepElements
{
    static object Element<T>(Job job, string handle, string name, Func<Brep, IEnumerable> items, Func<T, object> read) where T : IDisposable
    {
        using var brep = BrepRead.Bind(job, handle);
        var found = BrepTraversal.Walk<T, object>(() => items(brep), all => all is [var first, ..] ? read(first) : throw new OpError("NO_SUBELEMENT", $"the entity has no {name} to inspect"));
        var report = new Dictionary<string, object?> { ["index"] = 0 };
        return found is Dictionary<string, object?> more ? report.Concat(more).ToDictionary() : report.With(found);
    }

    static object OfShell(Job job, string handle, Func<Shell, object> read) => Element(job, handle, "shell", b => b.Shells, read);
    static object OfFace(Job job, string handle, Func<Face, object> read) => Element(job, handle, "face", b => b.Faces, read);
    static object OfEdge(Job job, string handle, Func<Edge, object> read) => Element(job, handle, "edge", b => b.Edges, read);
    static object OfVertex(Job job, string handle, Func<Vertex, object> read) => Element(job, handle, "vertex", b => b.Vertices, read);
    static object OfLoop(Job job, string handle, Func<BoundaryLoop, object> read) => Element(job, handle, "loop", BrepTraversal.LoopsOfFirstFace, read);

    static string Kind(object? geometry) => geometry switch
    {
        LineSegment3d => "line_seg",
        CircularArc3d => "circular_arc",
        EllipticalArc3d => "elliptical_arc",
        NurbCurve3d => "nurb_curve",
        ExternalCurve3d => "external_curve",
        Plane => "plane",
        Cylinder => "cylinder",
        Cone => "cone",
        Sphere => "sphere",
        Torus => "torus",
        NurbSurface => "nurb_surface",
        ExternalBoundedSurface => "external_bounded_surface",
        _ => "other"
    };

    [Op("inspect.shell.type", "Whether the first shell is exterior or interior")]
    static object ShellKind(Job job, string handle) => OfShell(job, handle, shell =>
    {
        var (type, status) = Reading.Get(() => shell.ShellType);
        var name = type switch { ShellType.ShellExterior => "exterior", ShellType.ShellInterior => "interior", _ => "unclassified" };
        return new { shell_type = name, status_code = status };
    });

    [Op("inspect.shell.complex", "Whether the first shell resolves to its lump")]
    static object ShellOwner(Job job, string handle) => OfShell(job, handle, shell =>
    {
        var status = Reading.Status(() => shell.Complex.Dispose());
        return new { complex_resolved = status == 0, status_code = status };
    });

    [Op("inspect.face.area", "Area of the first face")]
    static object Area(Job job, string handle) => OfFace(job, handle, face =>
    {
        var (area, status) = Reading.Get(() => face.GetArea());
        return new { area, status_code = status };
    });

    [Op("inspect.face.orientation", "Whether the first face points the same way as its surface")]
    static object FaceSense(Job job, string handle) => OfFace(job, handle, face =>
    {
        var (orient, status) = Reading.Get(() => face.IsOrientToSurface, true);
        return new { orient_to_surface = orient, status_code = status };
    });

    [Op("inspect.face.shell", "Whether the first face resolves to its shell")]
    static object FaceOwner(Job job, string handle) => OfFace(job, handle, face =>
    {
        var status = Reading.Status(() => face.Shell.Dispose());
        return new { shell_resolved = status == 0, status_code = status };
    });

    [Op("inspect.face.surface", "Surface object of the first face")]
    static object FaceSurface(Job job, string handle) => OfFace(job, handle, face =>
    {
        var (surface, status) = Reading.Get(() => face.Surface);
        using (surface)
        {
            var report = new Dictionary<string, object?> { ["surface_status"] = status, ["got_surface"] = surface is not null };
            return surface is null ? report : report.With(new { surface_kind = Kind(surface) });
        }
    });

    [Op("inspect.face.surface_type", "Kind of surface under the first face: plane, cylinder, cone, sphere, torus or NURBS")]
    static object SurfaceKind(Job job, string handle) => OfFace(job, handle, face =>
    {
        var (kind, status) = Reading.Get(() =>
        {
            using var whole = (ExternalBoundedSurface)face.Surface;
            using var under = whole.BaseSurface;
            return Kind(under);
        }, Kind(null));
        return new { surface_kind = kind, status_code = status };
    });

    [Op("inspect.face.surface_as_nurb", "Whether the first face converts to a NURBS surface")]
    static object FaceNurb(Job job, string handle) => OfFace(job, handle, face =>
    {
        var status = Reading.Status(() => face.GetSurfaceAsNurb().Dispose());
        return new { as_nurb_status = status, converted = status == 0 };
    });

    [Op("inspect.face.surface_as_trimmed_nurbs", "Number of trimmed NURBS patches of the first face")]
    static object FacePatches(Job job, string handle) => OfFace(job, handle, face =>
    {
        var (patches, status) = Reading.Get(() => face.GetSurfaceAsTrimmedNurbs());
        foreach (var patch in patches ?? []) patch.Dispose();
        return new { patch_count = patches?.Length ?? 0, status_code = status };
    });

    [Op("inspect.edge.curve", "Curve object of the first edge")]
    static object EdgeCurve(Job job, string handle) => OfEdge(job, handle, edge =>
    {
        var (curve, status) = Reading.Get(() => edge.Curve);
        using (curve)
        {
            var report = new Dictionary<string, object?> { ["curve_status"] = status, ["got_curve"] = curve is not null };
            return curve is null ? report : report.With(new { curve_kind = Kind(curve) });
        }
    });

    [Op("inspect.edge.curve_type", "Kind of curve under the first edge: line, arc, ellipse or NURBS")]
    static object CurveKind(Job job, string handle) => OfEdge(job, handle, edge =>
    {
        var (kind, status) = Reading.Get(() =>
        {
            using var whole = (ExternalCurve3d)edge.Curve;
            using var under = whole.NativeCurve;
            return Kind(under);
        }, Kind(null));
        return new { curve_kind = kind, status_code = status };
    });

    [Op("inspect.edge.curve_as_nurb", "Whether the first edge converts to a NURBS curve")]
    static object EdgeNurb(Job job, string handle) => OfEdge(job, handle, edge =>
    {
        var status = Reading.Status(() => edge.GetCurveAsNurb().Dispose());
        return new { as_nurb_status = status, converted = status == 0 };
    });

    [Op("inspect.edge.orientation", "Whether the first edge runs the same way as its curve")]
    static object EdgeSense(Job job, string handle) => OfEdge(job, handle, edge =>
    {
        var (orient, status) = Reading.Get(() => edge.IsOrientToCurve, true);
        return new { orient_to_curve = orient, status_code = status };
    });

    [Op("inspect.edge.vertices", "End points of the first edge")]
    static object Ends(Job job, string handle) => OfEdge(job, handle, edge =>
    {
        var report = new Dictionary<string, object?>();
        foreach (var (number, vertex) in new[] { (1, Reading.Get(() => edge.Vertex1)), (2, Reading.Get(() => edge.Vertex2)) })
        {
            report[$"vertex{number}_status"] = vertex.Status;
            using var end = vertex.Value;
            if (end is null) continue;
            var (point, status) = Reading.Get(() => end.Point);
            if (status == 0) report[$"vertex{number}"] = point;
        }
        return report;
    });

    [Op("inspect.vertex.point", "Position of the first vertex")]
    static object VertexPoint(Job job, string handle) => OfVertex(job, handle, vertex =>
    {
        var (point, status) = Reading.Get(() => vertex.Point);
        var report = new Dictionary<string, object?> { ["point_status"] = status };
        return status == 0 ? report.With(new { point }) : report;
    });

    [Op("inspect.loop.type", "Whether the first loop of the first face is exterior, interior or winding")]
    static object LoopKind(Job job, string handle) => OfLoop(job, handle, loop =>
    {
        var (type, status) = Reading.Get(() => loop.LoopType);
        var name = type switch { LoopType.LoopExterior => "exterior", LoopType.LoopInterior => "interior", LoopType.LoopWinding => "winding", _ => "unclassified" };
        return new { loop_type = name, status_code = status };
    });

    [Op("inspect.loop.face", "Whether the first loop of the first face resolves to its face")]
    static object LoopOwner(Job job, string handle) => OfLoop(job, handle, loop =>
    {
        var status = Reading.Status(() => loop.Face.Dispose());
        return new { face_resolved = status == 0, status_code = status };
    });
}
