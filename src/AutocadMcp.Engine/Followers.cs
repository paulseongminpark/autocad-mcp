using System.Runtime.InteropServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using AutocadMcp.Engine.Ops;

namespace AutocadMcp.Engine;

sealed class Followers : IDisposable
{
    [DllImport(Libraries.Acdb, EntryPoint = "?updateDimension@AcDbDimAssoc@@QEAA?AW4ErrorStatus@Acad@@_N0@Z")] static extern ErrorStatus Measure(nint link, byte update, byte skipReactors);
    [DllImport(Libraries.Acdb, EntryPoint = "?getDictionaryVariable@@YA_NPEAVAcDbDatabase@@PEB_WAEAVAcString@@@Z", CharSet = CharSet.Unicode)] static extern byte Variable(nint database, string name, ref AssocNative.Text value);

    static readonly RXClass Link = (RXClass)SystemObjects.ClassDictionary["AcDbDimAssoc"];
    static readonly RXClass Fill = RXObject.GetClass(typeof(Hatch)), Arrow = RXObject.GetClass(typeof(Leader));

    readonly Database db;
    readonly List<ObjectId> stale = [];
    readonly HashSet<ObjectId> seen = [];

    public Followers(Database db)
    {
        this.db = db;
        db.ObjectModified += Note;
    }

    public void Dispose() => db.ObjectModified -= Note;

    void Note(object sender, ObjectEventArgs e)
    {
        if (!e.DBObject.IsModifiedGraphics || e.DBObject.GetPersistentReactorIds() is not { } watchers) return;
        foreach (ObjectId id in watchers)
            if (!id.IsErased && (id.ObjectClass == Link || id.ObjectClass == Fill || id.ObjectClass == Arrow) && seen.Add(id)) stale.Add(id);
    }

    public void Update()
    {
        using var tr = db.TransactionManager.StartTransaction();
        if (!AssocNetwork.GetInstanceFromDatabase(db, false, "").IsNull && !AssocNative.EvaluationDisabled(db)) AssocManager.EvaluateTopLevelNetwork(db, null, 0);
        for (var i = 0; i < stale.Count; i++)
        {
            if (stale[i].IsErased) continue;
            var follower = tr.GetObject(stale[i], OpenMode.ForWrite, false, true);
            if (follower is Hatch hatch) Refill(hatch);
            else if (follower is Leader leader) leader.EvaluateLeader();
            else Measure(follower.UnmanagedObject, 1, 0);
        }
        tr.Commit();
    }

    public static void EvaluateFields(Database db)
    {
        AssocNative.Text kept = default;
        var chosen = Variable(db.UnmanagedObject, "FIELDEVAL", ref kept) != 0 && int.TryParse(kept.Take(), out var value) ? (FieldEvaluationOptions)value : FieldEvaluationOptions.Automatic;
        if (chosen.HasFlag(FieldEvaluationOptions.OnSave)) db.EvaluateFields(FieldEvaluationContext.Save);
    }

    static void Refill(Hatch hatch)
    {
        try
        {
            for (var i = 0; i < hatch.NumberOfLoops; i++)
            {
                if (hatch.GetAssociatedObjectIdsAt(i) is not { Count: > 0 } edges) continue;
                Hatches.InsertSources(hatch, i, hatch.LoopTypeAt(i), edges);
                hatch.RemoveLoopAt(i + 1);
            }
            hatch.EvaluateHatch(true);
        }
        catch (Autodesk.AutoCAD.Runtime.Exception)
        {
            hatch.RemoveAssociatedObjectIds();
            hatch.Associative = false;
        }
    }
}
