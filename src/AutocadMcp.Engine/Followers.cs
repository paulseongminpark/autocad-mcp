using System.Runtime.InteropServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using AutocadMcp.Engine.Ops;

namespace AutocadMcp.Engine;

sealed class Followers : IDisposable
{
    [DllImport(Libraries.Acdb, EntryPoint = "?getDictionaryVariable@@YA_NPEAVAcDbDatabase@@PEB_WAEAVAcString@@@Z", CharSet = CharSet.Unicode)] static extern byte Variable(nint database, string name, ref AssocNative.Text value);

    static readonly RXClass Filled = RXObject.GetClass(typeof(Hatch)), Arrow = RXObject.GetClass(typeof(Leader));

    readonly Database db;
    readonly bool closes;
    readonly List<ObjectId> stale = [];
    readonly HashSet<ObjectId> seen = [];
    readonly HashSet<ObjectId> moved = [], filled = [], changed = [], tied = [];
    readonly Dictionary<ObjectId, Boundary?> bounds = [];
    readonly Dictionary<ObjectId, Figure?> figures = [];
    bool behind, touched;
    System.Exception? misheard;

    public Followers(Database db, bool closes)
    {
        (this.db, this.closes) = (db, closes);
        db.ObjectOpenedForModify += Remember;
        db.ObjectModified += Changed;
        db.ObjectErased += Erased;
    }

    public int Erasures { get; private set; }

    public ObjectId[] Untied => [.. tied.Where(id => !id.IsNull && !id.IsErased && !IsTied(id)).OrderBy(id => id.Handle.Value)];

    static bool IsTied(ObjectId id)
    {
        using var hatch = id.Read<Hatch>();
        return hatch?.Associative ?? !DimensionTies.Of(id).IsNull;
    }

    public void Dispose()
    {
        db.ObjectOpenedForModify -= Remember;
        db.ObjectModified -= Changed;
        db.ObjectErased -= Erased;
        if (closes && touched) Commands.Finish(this);
    }

    void Hear(Action what)
    {
        touched = true;
        try { what(); }
        catch (System.Exception e) { misheard ??= e; }
    }

    void Remember(object sender, ObjectEventArgs e) => Hear(() =>
    {
        var id = e.DBObject.ObjectId;
        if (e.DBObject is Hatch hatch) { if (!bounds.ContainsKey(id)) bounds.Add(id, Boundary.Of(hatch)); }
        else if (!figures.ContainsKey(id) && Hatches(e.DBObject).Any()) figures.Add(id, Figure.Of(e.DBObject));
    });

    void Changed(object sender, ObjectEventArgs e) => Hear(() =>
    {
        behind = true;
        if (e.DBObject.IsModifiedGraphics) Note(e.DBObject);
    });

    void Erased(object sender, ObjectErasedEventArgs e) => Hear(() =>
    {
        Erasures++;
        if (!e.Erased) return;
        behind = true;
        Note(e.DBObject);
    });

    void Note(DBObject one)
    {
        changed.Add(one.ObjectId);
        filled.UnionWith(one is Hatch ? [one.ObjectId] : Hatches(one));
        foreach (ObjectId id in one.GetPersistentReactorIds() ?? [])
            if (id.IsErased) continue;
            else if (id.ObjectClass == DimensionTies.Link && one is Dimension or Leader or MLeader) moved.Add(id);
            else if ((id.ObjectClass == DimensionTies.Link || id.ObjectClass == Arrow) && seen.Add(id)) stale.Add(id);
    }

    static IEnumerable<ObjectId> Hatches(DBObject one) => (one.GetPersistentReactorIds() ?? []).Cast<ObjectId>().Where(id => !id.IsErased && id.ObjectClass == Filled);

    public void Settled(ObjectId hatch)
    {
        filled.Remove(hatch);
        bounds[hatch] = Boundary.Of(hatch);
    }

    public void LeaveToUs()
    {
        foreach (var id in filled) HatchTies.Forget(id);
    }

    (Figure? Was, Figure? Now) Source(ObjectId id)
    {
        var now = Figure.Of(id);
        return (figures.GetValueOrDefault(id, now), now);
    }

    public void Update()
    {
        if (misheard is not null) throw new OpError("CHANGE_NOT_FOLLOWED", $"a change could not be followed to the objects tied to it: {misheard.Message}");
        if (!behind) return;
        using (var tr = db.TransactionManager.StartTransaction())
        {
            if (!AssocNetwork.GetInstanceFromDatabase(db, false, "").IsNull && !AssocNative.EvaluationDisabled(db)) AssocManager.EvaluateTopLevelNetwork(db, null, 0);
            for (var i = 0; i < stale.Count; i++)
            {
                if (stale[i].IsErased) continue;
                var follower = tr.GetObject(stale[i], OpenMode.ForWrite, false, true);
                if (follower is Leader leader) leader.EvaluateLeader();
                else
                {
                    tied.Add(DimensionTies.On(follower));
                    DimensionTies.Measure(follower);
                }
            }
            foreach (var id in moved.Except(seen).ToArray())
                if (!id.IsErased && tr.GetObject(id, OpenMode.ForWrite, false, true) is var link && DimensionTies.IsAway(link, tr))
                {
                    tied.Add(DimensionTies.On(link));
                    DimensionTies.Remove(link);
                }
            tr.Commit();
        }
        var astray = new List<Astray>();
        foreach (var id in filled.ToArray())
        {
            if (id.IsErased || Boundary.Of(id) is not { } now) continue;
            tied.Add(id);
            var was = bounds.GetValueOrDefault(id, now) is { } old && now.HasTheSourcesOf(old) ? old : null;
            if (was is not null && now.MovedAsOneSince(was, Source, changed)) continue;
            var sources = now.Sources.SelectMany(ids => ids).ToArray();
            var stayed = was is null || now.IsWhere(was);
            if (!stayed && !sources.All(changed.Contains)) HatchTies.Change(id, hatch => hatch.Associative = false);
            else if (sources.FirstOrDefault(changed.Contains) is { IsNull: false } source) astray.Add(stayed && was is not null && new Sides(was, Source) is var sides ? new(id, source, sides.KeptBy, sides.Insides) : new(id, source));
        }
        LeaveToUs();
        HatchTrace.Follow(astray);
        stale.Clear();
        seen.Clear();
        moved.Clear();
        filled.Clear();
        changed.Clear();
        bounds.Clear();
        figures.Clear();
        behind = false;
    }

    public static void EvaluateFields(Database db)
    {
        AssocNative.Text kept = default;
        var chosen = Variable(db.UnmanagedObject, "FIELDEVAL", ref kept) != 0 && int.TryParse(kept.Take(), out var value) ? (FieldEvaluationOptions)value : FieldEvaluationOptions.Automatic;
        if (chosen.HasFlag(FieldEvaluationOptions.OnSave)) db.EvaluateFields(FieldEvaluationContext.Save);
    }
}
