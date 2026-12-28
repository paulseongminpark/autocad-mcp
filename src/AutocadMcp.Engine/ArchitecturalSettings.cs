using Autodesk.AutoCAD.DatabaseServices;
using AutocadMcp.Engine.Ops;

namespace AutocadMcp.Engine;

static class ArchitecturalSettings
{
    const string Settings = "AEC_VARS", Sizes = "AEC_VARS_DWG_SETUP";

    public static void Forget(Database db)
    {
        if (Of(db) is { IsNull: false } settings) Erase(settings, true);
    }

    public static void KeepOne(Database from, Database to, bool open)
    {
        var (given, own) = (Of(from), Of(to));
        if (given.IsNull) return;
        var plain = !HasStyles(to);
        if (plain && open) Take(to, own, given);
        var other = plain && !open ? own : given;
        if (!other.IsNull) Erase(other, true);
    }

    public static void GoneWhileReplayed(Database db, Action work)
    {
        var settings = Of(db);
        if (settings.IsNull) { work(); return; }
        Erase(settings, true);
        Unrecorded.Do(db, () => Erase(settings, false));
        work();
        Unrecorded.Do(db, () => Erase(settings, true));
        using var again = settings.Open(OpenMode.ForWrite, true);
        again.Erase(false);
        List(db, again);
    }

    static ObjectId Of(Database db) => In(db, All(db), Sizes);

    static ObjectId All(Database db) => In(db, db.NamedObjectsDictionaryId, Settings);

    static ObjectId In(Database db, ObjectId dictionary, string name) => dictionary.IsNull ? ObjectId.Null
        : db.OpenAndClose(tr => tr.GetObject(dictionary, OpenMode.ForRead) is DBDictionary held && held.Contains(name) ? held.GetAt(name) : ObjectId.Null);

    static bool HasStyles(Database db) => db.OpenAndClose(tr => Dictionaries.Entries((DBDictionary)tr.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead))
        .Any(e => e.Key.StartsWith("AEC", StringComparison.Ordinal) && e.Key.EndsWith("_STYLES", StringComparison.Ordinal)));

    static void Erase(ObjectId settings, bool gone)
    {
        using var held = settings.Open(OpenMode.ForWrite, true);
        held.Erase(gone);
    }

    static void Take(Database db, ObjectId own, ObjectId given)
    {
        using var wanted = given.Open(OpenMode.ForRead);
        using var same = (DBObject)wanted.Clone();
        if (own.IsNull) { List(db, same); return; }
        using var old = own.Open(OpenMode.ForWrite);
        old.HandOverTo(same, true, true);
    }

    static void List(Database db, DBObject settings)
    {
        if (All(db).IsNull)
        {
            using var named = (DBDictionary)db.NamedObjectsDictionaryId.Open(OpenMode.ForWrite);
            using var made = new DBDictionary();
            named.SetAt(Settings, made);
        }
        using var all = (DBDictionary)All(db).Open(OpenMode.ForWrite);
        all.SetAt(Sizes, settings);
    }
}
