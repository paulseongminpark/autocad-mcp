using System.Collections;
using Autodesk.AutoCAD.BoundaryRepresentation;

namespace AutocadMcp.Engine.Ops;

using Vertex = Autodesk.AutoCAD.BoundaryRepresentation.Vertex;

static class BrepTraversal
{
    public static T? First<T>(this IEnumerable items) where T : class => items.Cast<T>().FirstOrDefault();

    static object All(Job job, string handle, string key, Func<Brep, IEnumerable> items)
    {
        using var brep = BrepRead.Bind(job, handle);
        return new Dictionary<string, object> { [key] = items(brep).Cast<object>().Count() };
    }

    static object Under<T>(Job job, string handle, string key, string bound, Func<Brep, T?> parent, Func<T, IEnumerable> items) where T : class
    {
        using var brep = BrepRead.Bind(job, handle);
        var found = parent(brep);
        return new Dictionary<string, object> { [key] = found is null ? 0 : items(found).Cast<object>().Count(), [bound] = found is not null };
    }

    static BoundaryLoop? FirstLoop(Brep brep) => brep.Faces.First<Face>()?.Loops.First<BoundaryLoop>();

    [Op("traverse.brep.complexes", "Count the lumps of a solid")]
    static object Complexes(Job job, string handle) => All(job, handle, "complex_count", b => b.Complexes);

    [Op("traverse.brep.shells", "Count the shells of a solid")]
    static object Shells(Job job, string handle) => All(job, handle, "shell_count", b => b.Shells);

    [Op("traverse.brep.faces", "Count the faces of a solid")]
    static object Faces(Job job, string handle) => All(job, handle, "face_count", b => b.Faces);

    [Op("traverse.brep.edges", "Count the edges of a solid")]
    static object Edges(Job job, string handle) => All(job, handle, "edge_count", b => b.Edges);

    [Op("traverse.brep.vertices", "Count the vertices of a solid")]
    static object Vertices(Job job, string handle) => All(job, handle, "vertex_count", b => b.Vertices);

    [Op("traverse.complex.shells", "Count the shells of the first lump")]
    static object ComplexShells(Job job, string handle) => Under(job, handle, "shell_count", "complex_bound", b => b.Complexes.First<Complex>(), c => c.Shells);

    [Op("traverse.shell.faces", "Count the faces of the first shell")]
    static object ShellFaces(Job job, string handle) => Under(job, handle, "face_count", "shell_bound", b => b.Shells.First<Shell>(), s => s.Faces);

    [Op("traverse.face.loops", "Count the loops of the first face")]
    static object FaceLoops(Job job, string handle) => Under(job, handle, "loop_count", "face_bound", b => b.Faces.First<Face>(), f => f.Loops);

    [Op("traverse.loop.edges", "Count the edges of the first loop of the first face")]
    static object LoopEdges(Job job, string handle) => Under(job, handle, "edge_count", "loop_bound", FirstLoop, l => l.Edges);

    [Op("traverse.loop.vertices", "Count the singular vertices of the first loop of the first face")]
    static object LoopVertices(Job job, string handle)
    {
        var report = (Dictionary<string, object>)Under(job, handle, "vertex_count", "loop_bound", FirstLoop, l => l.Vertices);
        report["note"] = "loop-vertex applies to singularity loops";
        return report;
    }

    [Op("traverse.edge.loops", "Count the loops that use the first edge")]
    static object EdgeLoops(Job job, string handle) => Under(job, handle, "loop_count", "edge_bound", b => b.Edges.First<Edge>(), e => e.Loops);

    [Op("traverse.vertex.edges", "Count the edges at the first vertex")]
    static object VertexEdges(Job job, string handle) => Under(job, handle, "edge_count", "vertex_bound", b => b.Vertices.First<Vertex>(), v => v.Edges);

    [Op("traverse.vertex.loops", "Count the loops at the first vertex")]
    static object VertexLoops(Job job, string handle) => Under(job, handle, "loop_count", "vertex_bound", b => b.Vertices.First<Vertex>(), v => v.Loops);
}
