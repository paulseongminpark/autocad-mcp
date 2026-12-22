using System.Runtime.InteropServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;

namespace AutocadMcp.Engine.Ops;

static class AssociativeDimension
{
    enum Snap { End = 1, Mid = 2, Center = 3, Start = 13 }

    readonly record struct Anchor(ObjectId Entity, Snap Snap, long Segment, double Param, Point3d Point);

    static readonly RXClass[] Followed = [.. new[] { typeof(Line), typeof(Arc), typeof(Circle), typeof(Polyline) }.Select(RXObject.GetClass)];

    [Op("define.dimassoc.geometryDriven", "Make a dimension follow the lines, arcs, circles or polylines that lie on its definition points", Writes = true)]
    static object Associate(Job job, [Also("handle")] string dimensionHandle)
    {
        var dimension = job.Open<Dimension>(dimensionHandle, missing: "DIMENSION_NOT_FOUND");
        var wanted = DefinitionPoints(dimension);
        var anchors = Anchors(job.Open<BlockTableRecord>(dimension.OwnerId)).Where(a => wanted.Any(w => Same(w.Point, a.Point))).ToArray();
        var found = wanted.Select(w => (w.Index, Anchor: anchors.FirstOrDefault(a => Same(a.Point, w.Point)))).Where(f => !f.Anchor.Entity.IsNull).ToArray();
        if (found.Length == 0) throw new OpError("NO_GEOMETRY_AT_DIMENSION", "no end of a line, arc or polyline, middle of a line, or centre of an arc or circle lies on the definition points of this dimension");
        if (Present(dimension.ObjectId, out var old) == ErrorStatus.OK && !old.IsNull) Remove(job.Open<DBObject>(old, true).UnmanagedObject, 1);
        var id = AssocNetworks.Try("DIMASSOC_POST_FAILED", () => Post(dimension.ObjectId, found));
        return new { created = true, dimassoc_handle = id, dimension_handle = dimensionHandle, geometry_driven = true, definition_points = wanted.Length, attached_points = found.Length };
    }

    static bool Same(Point3d a, Point3d b) => a.DistanceTo(b) <= 1e-6;

    static (int Index, Point3d Point)[] DefinitionPoints(Dimension dimension) => dimension switch
    {
        AlignedDimension d => [(0, d.XLine1Point), (1, d.XLine2Point)],
        RotatedDimension d => [(0, d.XLine1Point), (1, d.XLine2Point)],
        RadialDimension d => [(1, d.Center)],
        DiametricDimension d => [(1, d.ChordPoint + (d.FarChordPoint - d.ChordPoint) / 2)],
        LineAngularDimension2 d => [(0, d.XLine1Start), (1, d.XLine1End), (2, d.XLine2Start), (3, d.XLine2End)],
        Point3AngularDimension d => [(0, d.XLine1Point), (1, d.XLine2Point), (2, d.CenterPoint)],
        ArcDimension d => [(0, d.XLine1Point), (1, d.XLine2Point), (2, d.CenterPoint)],
        OrdinateDimension d => [(1, d.DefiningPoint)],
        _ => throw new OpError("DIMASSOC_POST_FAILED", $"{dimension.GetRXClass().Name} cannot follow geometry")
    };

    static IEnumerable<Anchor> Anchors(BlockTableRecord block)
    {
        foreach (ObjectId id in block)
            if (Followed.Contains(id.ObjectClass))
            {
                Anchor[] anchors;
                using (var entity = id.Open(OpenMode.ForRead)) anchors = [.. Anchors(entity)];
                foreach (var anchor in anchors) yield return anchor;
            }
    }

    static IEnumerable<Anchor> Anchors(DBObject entity) => entity switch
    {
        Line l => [new(l.ObjectId, Snap.Start, 0, 0, l.StartPoint), new(l.ObjectId, Snap.End, 0, 1, l.EndPoint), new(l.ObjectId, Snap.Mid, 0, 0.5, l.StartPoint + l.Delta / 2)],
        Arc a => [new(a.ObjectId, Snap.Start, 0, a.StartParam, a.StartPoint), new(a.ObjectId, Snap.End, 0, a.EndParam, a.EndPoint), new(a.ObjectId, Snap.Center, 0, 0, a.Center)],
        Circle c => [new(c.ObjectId, Snap.Center, 0, 0, c.Center)],
        Polyline p => Enumerable.Range(0, p.NumberOfVertices).Select(i => i == p.NumberOfVertices - 1 && !p.Closed ? new Anchor(p.ObjectId, Snap.End, i, 1, p.EndPoint) : new Anchor(p.ObjectId, Snap.Start, i + 1, 0, p.GetPoint3dAt(i))),
        _ => []
    };

    const string Acdb = Libraries.Acdb;
    const int Room = 1024;

    [DllImport(Acdb, EntryPoint = "??2AcDbDimAssoc@@SAPEAX_K@Z")] static extern nint NewMemory(nuint size);
    [DllImport(Acdb, EntryPoint = "??0AcDbDimAssoc@@QEAA@XZ")] static extern nint NewAssoc(nint memory);
    [DllImport(Acdb, EntryPoint = "?setDimObjId@AcDbDimAssoc@@QEAA?AW4ErrorStatus@Acad@@AEBVAcDbObjectId@@@Z")] static extern ErrorStatus SetDimension(nint assoc, in ObjectId dimension);
    [DllImport(Acdb, EntryPoint = "?setPointRef@AcDbDimAssoc@@QEAA?AW4ErrorStatus@Acad@@HPEAVAcDbPointRef@@@Z")] static extern ErrorStatus SetPointRef(nint assoc, int index, nint pointRef);
    [DllImport(Acdb, EntryPoint = "?post@AcDbDimAssoc@@QEAA?AW4ErrorStatus@Acad@@VAcDbObjectId@@AEAV4@_N@Z")] static extern ErrorStatus Post(nint assoc, ObjectId dimension, out ObjectId id, byte active);
    [DllImport(Acdb, EntryPoint = "?acdbGetDimAssocId@@YA?AW4ErrorStatus@Acad@@VAcDbObjectId@@AEAV3@@Z")] static extern ErrorStatus Present(ObjectId dimension, out ObjectId id);
    [DllImport(Acdb, EntryPoint = "?removeAssociativity@AcDbDimAssoc@@QEAA?AW4ErrorStatus@Acad@@_N@Z")] static extern ErrorStatus Remove(nint assoc, byte force);
    [DllImport(Acdb, EntryPoint = "?close@AcDbObject@@QEAA?AW4ErrorStatus@Acad@@XZ")] static extern ErrorStatus Close(nint entity);
    [DllImport(Acdb, EntryPoint = "??0AcDbFullSubentPath@@QEAA@VAcDbObjectId@@I_J@Z")] static extern nint NewPath(nint memory, ObjectId entity, uint subentType, long marker);
    [DllImport(Acdb, EntryPoint = "??1AcDbFullSubentPath@@QEAA@XZ")] static extern void FreePath(nint path);
    [DllImport(Acdb, EntryPoint = "??0AcDbOsnapPointRef@@QEAA@W4OsnapType@AcDbPointRef@@PEBVAcDbFullSubentPath@@1PEBVAcGePoint3d@@PEAV2@@Z")] static extern nint NewPointRef(nint memory, Snap snap, nint path, nint other, nint point, nint last);
    [DllImport(Acdb, EntryPoint = "?setNearPointParam@AcDbOsnapPointRef@@QEAA?AW4ErrorStatus@Acad@@N@Z")] static extern ErrorStatus SetParam(nint pointRef, double param);
    [DllImport("acpal.dll", EntryPoint = "?acHeapAlloc@@YAPEAXPEAX_K@Z")] static extern nint Allocate(nint heap, nuint size);

    static unsafe ObjectId Post(ObjectId dimension, (int Index, Anchor Anchor)[] found)
    {
        var assoc = NewAssoc(NewMemory(Room));
        var path = stackalloc byte[128];
        foreach (var (index, anchor) in found)
        {
            NewPath((nint)path, anchor.Entity, (uint)SubentityType.Edge, anchor.Segment);
            var pointRef = NewPointRef(Allocate(0, Room), anchor.Snap, (nint)path, 0, 0, 0);
            FreePath((nint)path);
            SetParam(pointRef, anchor.Param);
            Check(SetPointRef(assoc, index, pointRef));
        }
        Check(SetDimension(assoc, dimension));
        Check(Post(assoc, dimension, out var id, 1));
        Close(assoc);
        return id;
    }

    static void Check(ErrorStatus status)
    {
        if (status != ErrorStatus.OK) throw new Autodesk.AutoCAD.Runtime.Exception(status);
    }
}
