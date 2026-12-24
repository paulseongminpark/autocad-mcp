using System.ComponentModel;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using static AutocadMcp.Engine.Ops.Entities;

namespace AutocadMcp.Engine.Ops;

static class Meshes
{
    [Op("write.entity.polygonmesh", "Create a polygon mesh from an m x n grid of points", Writes = true)]
    static object PolygonMesh(Job job, int mSize, int nSize, [Description("m_size * n_size points; n runs fastest")] Point3d[] points, bool mClosed = false, bool nClosed = false, string layer = "")
    {
        if (mSize < 2 || nSize < 2 || points.Length != mSize * nSize) throw new OpError("MISSING_ARG", "m_size and n_size must be 2 or more and points must hold m_size * n_size points");
        return job.Create(new PolygonMesh(PolyMeshType.SimpleMesh, mSize, nSize, new Point3dCollection(points), mClosed, nClosed), layer);
    }

    [Op("write.entity.polyfacemesh", "Create a polyface mesh", Writes = true)]
    static object PolyFaceMesh(Job job, [Also("vertices")] Point3d[] points,
        [Description("Each face lists 3 or 4 point numbers counted from 1; a minus sign hides the edge that starts there. Without faces, the first 4 points make one face")] int[][]? faces = null, string layer = "")
    {
        if (points.Length < 3) throw new OpError("MISSING_ARG", "points needs at least 3 points");
        if (points.Length > short.MaxValue) throw new OpError("INVALID_INPUT", "a polyface mesh holds at most 32767 points");
        faces ??= [points.Length == 3 ? [1, 2, 3] : [1, 2, 3, 4]];
        if (faces.Any(f => f.Length is not (3 or 4) || f.Any(i => i == 0 || Math.Abs(i) > points.Length)))
            throw new OpError("INVALID_ARGUMENT", $"a face lists 3 or 4 point numbers from 1 to {points.Length}");
        var mesh = new PolyFaceMesh();
        var parts = points.Select(p => new PolyFaceMeshVertex(p)).Concat<Entity>(faces.Select(f => new FaceRecord((short)f[0], (short)f[1], (short)f[2], (short)f[^1])));
        return job.CreateWithParts(mesh, layer, parts, p => _ = p is FaceRecord face ? mesh.AppendFaceRecord(face) : mesh.AppendVertex((PolyFaceMeshVertex)p)).With(new { vertex_count = points.Length, face_count = faces.Length });
    }

    [Op("write.entity.subdmesh", "Create a box-shaped subdivision mesh centered on the origin", Writes = true)]
    static object SubDMesh(Job job, double xLen = 1, double yLen = 1, double zLen = 1, string layer = "")
    {
        var mesh = new SubDMesh().Filled(m => Try("SUBDMESH_SET_FAILED", () => m.Setbox(Positive(xLen, "x_len"), Positive(yLen, "y_len"), Positive(zLen, "z_len"), 1, 1, 1, 0)));
        return job.Create(mesh, layer, new { kind = "AcDbSubDMesh" });
    }
}
