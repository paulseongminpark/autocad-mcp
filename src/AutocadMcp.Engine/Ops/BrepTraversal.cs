using System.Collections;
using Autodesk.AutoCAD.BoundaryRepresentation;

namespace AutocadMcp.Engine.Ops;

using Vertex = Autodesk.AutoCAD.BoundaryRepresentation.Vertex;

static class BrepTraversal
{
    public static TResult Walk<T, TResult>(Func<IEnumerable> items, Func<T[], TResult> use) where T : IDisposable
    {
        var found = new List<T>();
        try { return use(Whole() ? [.. found] : []); }
        finally { foreach (var item in found) item.Dispose(); }

        bool Whole()
        {
            try { foreach (T item in items()) found.Add(item); }
            catch (Autodesk.AutoCAD.BoundaryRepresentation.Exception) { return false; }
            return true;
        }
    }

    static int Count(Func<IEnumerable> items) => Walk<IDisposable, int>(items, found => found.Length);

    public static IEnumerable LoopsOfFirstFace(Brep brep)
    {
        foreach (Face face in brep.Faces)
            using (face)
            {
                foreach (BoundaryLoop loop in face.Loops) yield return loop;
                yield break;
            }
    }

    static object All(Job job, string handle, string key, Func<Brep, IEnumerable> items)
    {
        using var brep = BrepRead.Bind(job, handle);
        return new Dictionary<string, object> { [key] = Count(() => items(brep)) };
    }

    static Dictionary<string, object> Under<T>(Job job, string handle, string key, string bound, Func<Brep, IEnumerable> parents, Func<T, IEnumerable> items) where T : IDisposable
    {
        using var brep = BrepRead.Bind(job, handle);
        return Walk<T, Dictionary<string, object>>(() => parents(brep), found => new() { [key] = found is [var parent, ..] ? Count(() => items(parent)) : 0, [bound] = found.Length > 0 });
    }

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
    static object ComplexShells(Job job, string handle) => Under<Complex>(job, handle, "shell_count", "complex_bound", b => b.Complexes, c => c.Shells);

    [Op("traverse.shell.faces", "Count the faces of the first shell")]
    static object ShellFaces(Job job, string handle) => Under<Shell>(job, handle, "face_count", "shell_bound", b => b.Shells, s => s.Faces);

    [Op("traverse.face.loops", "Count the loops of the first face")]
    static object FaceLoops(Job job, string handle) => Under<Face>(job, handle, "loop_count", "face_bound", b => b.Faces, f => f.Loops);

    [Op("traverse.loop.edges", "Count the edges of the first loop of the first face")]
    static object LoopEdges(Job job, string handle) => Under<BoundaryLoop>(job, handle, "edge_count", "loop_bound", LoopsOfFirstFace, l => l.Edges);

    [Op("traverse.loop.vertices", "Count the singular vertices of the first loop of the first face")]
    static object LoopVertices(Job job, string handle)
    {
        var report = Under<BoundaryLoop>(job, handle, "vertex_count", "loop_bound", LoopsOfFirstFace, l => l.Vertices);
        report["note"] = "loop-vertex applies to singularity loops";
        return report;
    }

    [Op("traverse.edge.loops", "Count the loops that use the first edge")]
    static object EdgeLoops(Job job, string handle) => Under<Edge>(job, handle, "loop_count", "edge_bound", b => b.Edges, e => e.Loops);

    [Op("traverse.vertex.edges", "Count the edges at the first vertex")]
    static object VertexEdges(Job job, string handle) => Under<Vertex>(job, handle, "edge_count", "vertex_bound", b => b.Vertices, v => v.Edges);

    [Op("traverse.vertex.loops", "Count the loops at the first vertex")]
    static object VertexLoops(Job job, string handle) => Under<Vertex>(job, handle, "loop_count", "vertex_bound", b => b.Vertices, v => v.Loops);
}
