using System.Runtime.InteropServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using AutocadMcp.Engine.Ops;

namespace AutocadMcp.Engine;

static class HatchTies
{
    enum Act { Watch = 1, Forget = 4 }

    [StructLayout(LayoutKind.Sequential)] readonly record struct Points(nint First, int Room, int Count, long Growth = 8);

    const int Always = 4;

    [DllImport("accore.dll", EntryPoint = "?acedManageHatchEditorReactor@@YA?AW4ErrorStatus@Acad@@VAcDbObjectId@@W4AcHatchEdReact@@0W4AcHatchNotifier@@_N@Z")] static extern ErrorStatus Manage(ObjectId hatch, Act act, ObjectId changed, int notice, byte alone);
    [DllImport(Libraries.Acdb, EntryPoint = "?setAssocObjIdsAt@AcDbImpHatch@@QEAA?AW4ErrorStatus@Acad@@HAEBV?$AcArray@VAcDbObjectId@@V?$AcArrayMemCopyReallocator@VAcDbObjectId@@@@@@@Z")] static extern ErrorStatus SetSources(nint inner, int loop, nint sources);
    [DllImport(Libraries.Acdb, EntryPoint = "?addPersistentReactor@AcDbObject@@QEAA?AW4ErrorStatus@Acad@@VAcDbObjectId@@@Z")] static extern ErrorStatus Notify(nint source, ObjectId hatch);

    [DllImport(Libraries.Acdb, EntryPoint = "?hatchSeedPoints@AcDbImpHatch@@QEBAAEBV?$AcArray@VAcGePoint2d@@V?$AcArrayMemCopyReallocator@VAcGePoint2d@@@@@@XZ")] static extern nint Insides(nint inner);
    [DllImport(Libraries.Acdb, EntryPoint = "?acdbSetHatchSeedPoints@@YA?AW4ErrorStatus@Acad@@PEAVAcDbHatch@@AEAV?$AcArray@VAcGePoint2d@@V?$AcArrayMemCopyReallocator@VAcGePoint2d@@@@@@@Z")] static extern ErrorStatus SetInsides(nint hatch, nint points);

    public static void Watch(ObjectId hatch, ObjectId changed) => Manage(hatch, Act.Watch, changed, Always, 0);

    public static void Forget(ObjectId hatch) => Manage(hatch, Act.Forget, ObjectId.Null, 0, 0);

    public static unsafe void PlaceInside(Hatch hatch, Point2d[] points)
    {
        fixed (Point2d* first = points)
        {
            var given = new Points((nint)first, points.Length, points.Length);
            Interop.Check((int)SetInsides(hatch.UnmanagedObject, (nint)(&given)));
        }
    }

    public static unsafe Point2d[] Inside(Hatch hatch)
    {
        var kept = *(Points*)Insides(Inner(hatch));
        return new ReadOnlySpan<Point2d>((void*)kept.First, kept.Count).ToArray();
    }

    static void MarkAsFaces(Hatch hatch, int[] loops)
    {
        var outer = Enumerable.Range(0, hatch.NumberOfLoops).Any(i => hatch.LoopTypeAt(i).HasFlag(HatchLoopTypes.External)) ? HatchLoopTypes.Default : HatchLoopTypes.External;
        var wrong = loops.Where(i => !hatch.LoopTypeAt(i).HasFlag(HatchLoopTypes.Derived | outer)).ToArray();
        if (wrong.Length == 0) return;
        foreach (var i in wrong)
        {
            var was = hatch.GetLoopAt(i);
            var face = new HatchLoop(was.LoopType | HatchLoopTypes.Derived | outer);
            if (was.IsPolyline) foreach (BulgeVertex corner in was.Polyline) face.Polyline.Add(corner);
            else foreach (Curve2d edge in was.Curves) face.Curves.Add(edge);
            hatch.RemoveLoopAt(i);
            hatch.InsertLoopAt(i, face);
        }
        hatch.EvaluateHatch(false);
    }

    static nint Inner(Hatch hatch) => Marshal.ReadIntPtr(hatch.UnmanagedObject, nint.Size);

    public static void Tie(ObjectId id, ObjectId[][] sources, bool locked = false, params int[] faces)
    {
        using var tr = id.Database.TransactionManager.StartOpenCloseTransaction();
        var hatch = (Hatch)tr.GetObject(id, OpenMode.ForWrite, false, locked);
        hatch.Associative = false;
        MarkAsFaces(hatch, faces);
        hatch.Associative = true;
        foreach (var (loop, tied) in sources.Index().Where(s => s.Item.Length > 0))
        {
            using var ids = new ObjectIdCollection(tied);
            Interop.Check((int)SetSources(Inner(hatch), loop, ids.UnmanagedObject));
        }
        foreach (var source in sources.SelectMany(tied => tied).Where(s => !s.IsErased).Distinct())
            if (Notify(tr.GetObject(source, OpenMode.ForWrite, false, locked).UnmanagedObject, id) is not (ErrorStatus.OK or ErrorStatus.DuplicateKey) and var refused) Interop.Check((int)refused);
        tr.Commit();
    }

    public static void Change(ObjectId id, Action<Hatch> act)
    {
        using var tr = id.Database.TransactionManager.StartOpenCloseTransaction();
        act((Hatch)tr.GetObject(id, OpenMode.ForWrite, false, true));
        tr.Commit();
    }

    public static ObjectId[][]? Sources(ObjectId id)
    {
        using var hatch = id.Read<Hatch>();
        return Sources(hatch);
    }

    public static ObjectId[][]? Sources(Hatch? hatch) =>
        hatch is { Associative: true } ? [.. Enumerable.Range(0, hatch.NumberOfLoops).Select(i => hatch.GetAssociatedObjectIdsAt(i).Cast<ObjectId>().ToArray())] : null;

    public static double Size(Hatch hatch) => hatch.Bounds is { } box && box.MinPoint.DistanceTo(box.MaxPoint) is > 0 and var size ? size : 1;
}
