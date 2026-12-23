using System.ComponentModel;
using System.Runtime.InteropServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Surface = Autodesk.AutoCAD.DatabaseServices.Surface;

namespace AutocadMcp.Engine.Ops;

static class Subentities
{
    const string Kinds = "face, edge or vertex";

    [DllImport(Libraries.Acdb, EntryPoint = "??0AcDbFullSubentPath@@QEAA@VAcDbObjectId@@I_J@Z")]
    static extern nint NewPath(nint self, nint id, uint type, long index);

    [DllImport(Libraries.Acdb, EntryPoint = "??1AcDbFullSubentPath@@QEAA@XZ")]
    static extern void FreePath(nint self);

    [DllImport(Libraries.Acdb, EntryPoint = "?getSubentClassId@AcDbEntity@@UEBA?AW4ErrorStatus@Acad@@AEBVAcDbFullSubentPath@@PEAU_GUID@@@Z")]
    static extern int ClassIdStatus(nint entity, nint path, out Guid classId);

    static unsafe int ClassStatus(Entity entity, SubentityType kind, int index)
    {
        var path = stackalloc byte[128];
        NewPath((nint)path, entity.ObjectId.OldIdPtr, (uint)kind, index);
        try { return ClassIdStatus(entity.UnmanagedObject, (nint)path, out _); }
        finally { FreePath((nint)path); }
    }

    static (Entity Entity, FullSubentityPath Path, Dictionary<string, object?> Report, SubentityType Kind) Pick(Job job, string handle, int index, string type)
    {
        var entity = job.Find<Entity>(handle);
        var kind = type switch
        {
            "face" => SubentityType.Face,
            "edge" => SubentityType.Edge,
            "vertex" => SubentityType.Vertex,
            _ => throw new OpError("INVALID_ARGUMENT", $"subent_type must be {Kinds}")
        };
        return (entity, new FullSubentityPath([entity.ObjectId], new SubentityId(kind, (long)index)), new() { ["subent_type"] = type, ["marker"] = index }, kind);
    }

    static Dictionary<string, object?> AddExtents(this Dictionary<string, object?> report, Extents3d box) => report.With(new { min = box.MinPoint, max = box.MaxPoint });

    [Op("inspect.subentity.geom_extents", "Bounding box of one face, edge or vertex")]
    static object Extents(Job job, string handle, int subentIndex = 1, [Description(Kinds)] string subentType = "face")
    {
        var (entity, path, report, _) = Pick(job, handle, subentIndex, subentType);
        var (box, status) = Reading.Get(() => entity.GetSubentityGeometricExtents(path));
        report["extents_status"] = status;
        report["has_extents"] = status == 0;
        return status == 0 ? report.AddExtents(box) : report;
    }

    [Op("inspect.subentity.class_id", "Whether a subentity has a COM class id")]
    static object ClassId(Job job, string handle, int subentIndex = 1, [Description(Kinds)] string subentType = "face")
    {
        var (entity, _, report, kind) = Pick(job, handle, subentIndex, subentType);
        var status = ClassStatus(entity, kind, subentIndex);
        return report.With(new { class_id_status = status, resolved = status == 0 });
    }

    [Op("inspect.subentity.ptr", "Class and bounding box of a subentity taken out as its own entity")]
    static object Materialize(Job job, string handle, int subentIndex = 1, [Description(Kinds)] string subentType = "face")
    {
        var (entity, path, report, _) = Pick(job, handle, subentIndex, subentType);
        using var part = Reading.Get(() => entity.GetSubentity(path)).Value;
        report["materialized"] = part is not null;
        if (part is null) return report;
        report["sub_class"] = part.GetRXClass().Name;
        var (box, status) = Reading.Get(() => EntityExtents.Exact(part));
        return status == 0 ? report.AddExtents(box) : report;
    }

    [Op("inspect.subentity.color", "Color of one face or edge of a solid, surface or mesh")]
    static object FaceColor(Job job, string handle, int subentIndex = 1, [Description(Kinds)] string subentType = "face")
    {
        var (entity, path, report, _) = Pick(job, handle, subentIndex, subentType);
        (string Class, Func<SubentityId, Color> Read) source = entity switch
        {
            Solid3d solid => ("AcDb3dSolid", solid.GetSubentityColor),
            Surface surface => ("AcDbSurface", surface.GetSubentityColor),
            SubDMesh mesh => ("AcDbSubDMesh", mesh.GetSubentColor),
            _ => throw new OpError("UNSUPPORTED_ENTITY", "inspect.subentity.color needs a 3D solid, surface or mesh")
        };
        var (color, status) = Reading.Get(() => source.Read(path.SubentId), new Color());
        return report.With(new { supported_class = source.Class, color_status = status, color_method = (int)color.ColorMethod, color_index = (int)color.ColorIndex, rgb = new int[] { color.Red, color.Green, color.Blue } });
    }

    [Op("inspect.subentity.markers_at_path", "Graphics markers that draw one subentity")]
    static object Markers(Job job, string handle, int subentIndex = 1, [Description(Kinds)] string subentType = "face")
    {
        var (entity, path, report, _) = Pick(job, handle, subentIndex, subentType);
        var (found, status) = Reading.Get(() => entity.GetGraphicsMarkersAtSubentityPathIntPtr(path));
        var markers = found?.Cast<IntPtr>().Select(m => (long)m).ToArray() ?? [];
        return report.With(new { markers_status = status, marker_count = markers.Length, markers });
    }

    [Op("inspect.subentity.path_at_marker", "Number of subentity paths drawn by one graphics marker")]
    static object Paths(Job job, string handle, int subentIndex = 1, [Description(Kinds)] string subentType = "face")
    {
        var (entity, _, report, kind) = Pick(job, handle, subentIndex, subentType);
        if (entity is Hatch && job.Host == "side_database") throw new OpError(OpError.DocumentRequired, "a hatch has graphics markers only in an open document");
        var (found, status) = Reading.Get(() => entity.GetSubentityPathsAtGraphicsMarker(kind, new IntPtr(subentIndex), Point3d.Origin, Matrix3d.Identity, null));
        return report.With(new { path_status = status, path_count = found?.Length ?? 0, pick_point = Point3d.Origin });
    }
}
