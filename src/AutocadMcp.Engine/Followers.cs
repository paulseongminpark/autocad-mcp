using System.Runtime.InteropServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using AutocadMcp.Engine.Ops;

namespace AutocadMcp.Engine;

sealed class Followers : IDisposable
{
    [DllImport(Libraries.Acdb, EntryPoint = "?updateDimension@AcDbDimAssoc@@QEAA?AW4ErrorStatus@Acad@@_N0@Z")] static extern ErrorStatus Measure(nint link, byte update, byte skipReactors);
    [DllImport(Libraries.Acdb, EntryPoint = "?getDictionaryVariable@@YA_NPEAVAcDbDatabase@@PEB_WAEAVAcString@@@Z", CharSet = CharSet.Unicode)] static extern byte Variable(nint database, string name, ref AssocNative.Text value);

    static readonly RXClass Link = (RXClass)SystemObjects.ClassDictionary["AcDbDimAssoc"];
    static readonly RXClass Filled = RXObject.GetClass(typeof(Hatch)), Arrow = RXObject.GetClass(typeof(Leader));

    readonly Database db;
    readonly List<ObjectId> stale = [];
    readonly HashSet<ObjectId> seen = [];
    readonly Dictionary<ObjectId, ObjectId> bounded = [];
    readonly Dictionary<ObjectId, Outline?> before = [];

    public Followers(Database db)
    {
        this.db = db;
        db.ObjectOpenedForModify += Remember;
        db.ObjectModified += Changed;
        db.ObjectErased += Erased;
    }

    public void Dispose()
    {
        db.ObjectOpenedForModify -= Remember;
        db.ObjectModified -= Changed;
        db.ObjectErased -= Erased;
    }

    void Remember(object sender, ObjectEventArgs e)
    {
        if (e.DBObject is Hatch hatch) before.TryAdd(hatch.ObjectId, Outline.Of(hatch));
    }

    void Changed(object sender, ObjectEventArgs e)
    {
        if (e.DBObject.IsModifiedGraphics) Note(e.DBObject);
    }

    void Erased(object sender, ObjectErasedEventArgs e)
    {
        if (e.Erased) Note(e.DBObject);
    }

    void Note(DBObject changed)
    {
        foreach (ObjectId id in changed.GetPersistentReactorIds() ?? [])
            if (id.IsErased) continue;
            else if (id.ObjectClass == Filled) bounded.TryAdd(id, changed.ObjectId);
            else if ((id.ObjectClass == Link || id.ObjectClass == Arrow) && seen.Add(id)) stale.Add(id);
    }

    public void Update()
    {
        using (var tr = db.TransactionManager.StartTransaction())
        {
            if (!AssocNetwork.GetInstanceFromDatabase(db, false, "").IsNull && !AssocNative.EvaluationDisabled(db)) AssocManager.EvaluateTopLevelNetwork(db, null, 0);
            for (var i = 0; i < stale.Count; i++)
            {
                if (stale[i].IsErased) continue;
                var follower = tr.GetObject(stale[i], OpenMode.ForWrite, false, true);
                if (follower is Leader leader) leader.EvaluateLeader();
                else Measure(follower.UnmanagedObject, 1, 0);
            }
            tr.Commit();
        }
        foreach (var (id, was) in before.ToArray())
            if (was is not null && !id.IsErased && !bounded.ContainsKey(id) && Outline.Of(id) is { } now && now.Sources == was.Sources && now.Loops != was.Loops) HatchTies.Untie(id);
        HatchTies.Follow([.. bounded.Where(b => !b.Key.IsErased).Select(b => (b.Key, b.Value))]);
    }

    public static void EvaluateFields(Database db)
    {
        AssocNative.Text kept = default;
        var chosen = Variable(db.UnmanagedObject, "FIELDEVAL", ref kept) != 0 && int.TryParse(kept.Take(), out var value) ? (FieldEvaluationOptions)value : FieldEvaluationOptions.Automatic;
        if (chosen.HasFlag(FieldEvaluationOptions.OnSave)) db.EvaluateFields(FieldEvaluationContext.Save);
    }

    sealed record Outline(string Loops, string Sources)
    {
        public static Outline? Of(ObjectId id)
        {
            using var hatch = id.Read<Hatch>();
            return Of(hatch);
        }

        public static Outline? Of(Hatch? hatch) => HatchTies.Sources(hatch) is not { } sources ? null
            : new(string.Join(' ', Enumerable.Range(0, hatch!.NumberOfLoops).Select(hatch.GetLoopAt).SelectMany(Corners)), string.Join(' ', sources.SelectMany(ids => ids)));

        static IEnumerable<Point2d> Corners(HatchLoop loop) => loop.IsPolyline
            ? loop.Polyline.Cast<BulgeVertex>().Select(v => v.Vertex)
            : loop.Curves.Cast<Curve2d>().SelectMany(c => new[] { c.StartPoint, c.EndPoint });
    }
}
