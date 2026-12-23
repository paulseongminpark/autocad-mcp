using System.Runtime.InteropServices;
using Autodesk.AutoCAD.ApplicationServices.Core;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using AutocadMcp.Engine.Ops;

namespace AutocadMcp.Engine;

static class HatchTies
{
    enum Act { Watch = 1, Forget = 4 }

    const int Always = 4, Finest = -3, Coarsest = 1;

    [DllImport("accore.dll", EntryPoint = "?acedManageHatchEditorReactor@@YA?AW4ErrorStatus@Acad@@VAcDbObjectId@@W4AcHatchEdReact@@0W4AcHatchNotifier@@_N@Z")] static extern ErrorStatus Manage(ObjectId hatch, Act act, ObjectId changed, int notice, byte alone);
    [DllImport(Libraries.Acdb, EntryPoint = "?setAssocObjIdsAt@AcDbImpHatch@@QEAA?AW4ErrorStatus@Acad@@HAEBV?$AcArray@VAcDbObjectId@@V?$AcArrayMemCopyReallocator@VAcDbObjectId@@@@@@@Z")] static extern ErrorStatus SetSources(nint inner, int loop, nint sources);
    [DllImport(Libraries.Acdb, EntryPoint = "?addPersistentReactor@AcDbObject@@QEAA?AW4ErrorStatus@Acad@@VAcDbObjectId@@@Z")] static extern ErrorStatus Notify(nint source, ObjectId hatch);

    public static void Follow(IEnumerable<(ObjectId Hatch, ObjectId Changed)> changes)
    {
        var waiting = changes.Select(c => (c.Hatch, c.Changed, Sources: Sources(c.Hatch), Power: Sight.Power(Size(c.Hatch)))).Where(h => h.Sources is not null).ToList();
        if (waiting.Count == 0) return;
        foreach (var h in waiting) Forget(h.Hatch);
        using var sight = new Sight();
        for (var height = waiting.Min(h => h.Power) + Finest; waiting.Count > 0; height++)
        {
            var due = waiting.Where(h => height >= h.Power + Finest).ToArray();
            if (due.Length == 0) continue;
            sight.Show(height);
            foreach (var h in due)
            {
                if (height > h.Power + Finest) Tie(h.Hatch, h.Sources!, true);
                Manage(h.Hatch, Act.Watch, h.Changed, Always, 0);
            }
            Application.DocumentManager.MdiActiveDocument.Editor.Command(Commands.Nothing);
            foreach (var h in due) Forget(h.Hatch);
            waiting.RemoveAll(h => height == h.Power + Coarsest || height >= h.Power + Finest && Sources(h.Hatch) is not null);
        }
    }

    public static void Tie(ObjectId id, ObjectId[][] sources, bool locked = false)
    {
        using var tr = id.Database.TransactionManager.StartOpenCloseTransaction();
        var hatch = (Hatch)tr.GetObject(id, OpenMode.ForWrite, false, locked);
        hatch.Associative = false;
        hatch.Associative = true;
        foreach (var (loop, tied) in sources.Index().Where(s => s.Item.Length > 0))
        {
            using var ids = new ObjectIdCollection(tied);
            Interop.Check((int)SetSources(Marshal.ReadIntPtr(hatch.UnmanagedObject, nint.Size), loop, ids.UnmanagedObject));
            foreach (var source in tied.Where(s => !s.IsErased)) Interop.Check((int)Notify(tr.GetObject(source, OpenMode.ForWrite, false, locked).UnmanagedObject, id));
        }
        tr.Commit();
    }

    public static void Untie(ObjectId id)
    {
        using var tr = id.Database.TransactionManager.StartOpenCloseTransaction();
        ((Hatch)tr.GetObject(id, OpenMode.ForWrite, false, true)).Associative = false;
        tr.Commit();
    }

    public static ObjectId[][]? Sources(ObjectId id)
    {
        using var hatch = id.Read<Hatch>();
        return Sources(hatch);
    }

    public static ObjectId[][]? Sources(Hatch? hatch) =>
        hatch is { Associative: true } ? [.. Enumerable.Range(0, hatch.NumberOfLoops).Select(i => hatch.GetAssociatedObjectIdsAt(i).Cast<ObjectId>().ToArray())] : null;

    static void Forget(ObjectId hatch) => Manage(hatch, Act.Forget, ObjectId.Null, 0, 0);

    static double Size(ObjectId id)
    {
        using var hatch = id.Read<Hatch>();
        return hatch?.Bounds is { } box && box.MinPoint.DistanceTo(box.MaxPoint) is > 0 and var size ? size : 1;
    }
}
