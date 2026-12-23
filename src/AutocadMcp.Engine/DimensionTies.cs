using System.Runtime.InteropServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;

namespace AutocadMcp.Engine;

static class DimensionTies
{
    public static readonly RXClass Link = (RXClass)SystemObjects.ClassDictionary["AcDbDimAssoc"];

    [DllImport(Libraries.Acdb, EntryPoint = "?updateDimension@AcDbDimAssoc@@QEAA?AW4ErrorStatus@Acad@@_N0@Z")] static extern ErrorStatus Measure(nint link, byte update, byte skipReactors);
    [DllImport(Libraries.Acdb, EntryPoint = "?removeAssociativity@AcDbDimAssoc@@QEAA?AW4ErrorStatus@Acad@@_N@Z")] static extern ErrorStatus Remove(nint link, byte force);
    [DllImport(Libraries.Acdb, EntryPoint = "?acdbGetDimAssocId@@YA?AW4ErrorStatus@Acad@@VAcDbObjectId@@AEAV3@@Z")] static extern ErrorStatus Present(ObjectId dimension, out ObjectId link);
    [DllImport(Libraries.Acdb, EntryPoint = "?dimObjId@AcDbDimAssoc@@QEBA?AVAcDbObjectId@@XZ")] static extern nint Dimension(nint link, out ObjectId dimension);
    [DllImport(Libraries.Acdb, EntryPoint = "?pointRef@AcDbDimAssoc@@QEBAPEBVAcDbPointRef@@H@Z")] static extern nint Anchor(nint link, int index);
    [DllImport(Libraries.Acdb, EntryPoint = "?evalPoint@AcDbOsnapPointRef@@UEAA?AW4ErrorStatus@Acad@@AEAVAcGePoint3d@@@Z")] static extern ErrorStatus Place(nint anchor, ref Point3d at);
    [DllImport(Libraries.Acdb, EntryPoint = "?getIdPath@AcDbOsnapPointRef@@QEBA?AW4ErrorStatus@Acad@@AEAVAcDbFullSubentPath@@@Z")] static extern ErrorStatus On(nint anchor, nint path);
    [DllImport(Libraries.Acdb, EntryPoint = "?getIntIdPath@AcDbOsnapPointRef@@QEBA?AW4ErrorStatus@Acad@@AEAVAcDbFullSubentPath@@@Z")] static extern ErrorStatus Crossed(nint anchor, nint path);
    [DllImport(Libraries.Acdb, EntryPoint = "?removePointRef@AcDbDimAssoc@@QEAA?AW4ErrorStatus@Acad@@H@Z")] static extern ErrorStatus LetGo(nint link, int index);

    const int Anchors = 4;

    public static void Measure(DBObject link) => Measure(link.UnmanagedObject, 1, 0);

    public static void Remove(DBObject link) => Remove(link.UnmanagedObject, 1);

    public static void KeepOnly(DBObject link, Func<ObjectId, bool> wanted)
    {
        var anchors = Enumerable.Range(0, Anchors).Where(i => Anchor(link.UnmanagedObject, i) != 0).ToArray();
        var unwanted = anchors.Where(i => !Entities(Anchor(link.UnmanagedObject, i)).All(wanted)).ToArray();
        if (unwanted.Length == anchors.Length) Remove(link);
        else foreach (var i in unwanted) Interop.Check((int)LetGo(link.UnmanagedObject, i));
    }

    static ObjectId[] Entities(nint anchor)
    {
        using SubentPath first = new(), second = new();
        On(anchor, first.At);
        Crossed(anchor, second.At);
        return [.. new[] { first, second }.SelectMany(path => path.Entities.Take(1)).Where(id => !id.IsNull)];
    }

    public static ObjectId Of(ObjectId dimension) => Present(dimension, out var link) == ErrorStatus.OK ? link : ObjectId.Null;

    public static ObjectId On(DBObject link)
    {
        Dimension(link.UnmanagedObject, out var dimension);
        return dimension;
    }

    public static bool IsAway(DBObject link, Transaction tr)
    {
        var id = On(link);
        return !id.IsNull && !id.IsErased && !Points(tr.GetObject(id, OpenMode.ForRead)).Any(point =>
        {
            var at = Point3d.Origin;
            return Anchor(link.UnmanagedObject, point.Index) is not 0 and var anchor && Place(anchor, ref at) == ErrorStatus.OK && Same(at, point.At);
        });
    }

    public static bool Same(Point3d a, Point3d b) => a.DistanceTo(b) <= 1e-6;

    public static (int Index, Point3d At)[] Points(DBObject dimension) => dimension switch
    {
        AlignedDimension d => [(0, d.XLine1Point), (1, d.XLine2Point)],
        RotatedDimension d => [(0, d.XLine1Point), (1, d.XLine2Point)],
        RadialDimension d => [(1, d.Center)],
        RadialDimensionLarge d => [(1, d.Center)],
        DiametricDimension d => [(1, d.ChordPoint + (d.FarChordPoint - d.ChordPoint) / 2)],
        LineAngularDimension2 d => [(0, d.XLine1Start), (1, d.XLine1End), (2, d.XLine2Start), (3, d.XLine2End)],
        Point3AngularDimension d => [(0, d.XLine1Point), (1, d.XLine2Point), (2, d.CenterPoint)],
        ArcDimension d => [(0, d.XLine1Point), (1, d.XLine2Point), (2, d.CenterPoint)],
        OrdinateDimension d => [(1, d.DefiningPoint)],
        Leader d => [(0, d.FirstVertex)],
        MLeader d => [.. d.GetLeaderIndexes().Cast<int>().SelectMany(i => d.GetLeaderLineIndexes(i).Cast<int>()).Select(i => (i, d.GetFirstVertex(i)))],
        _ => []
    };
}
