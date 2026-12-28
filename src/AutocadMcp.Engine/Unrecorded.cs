using Autodesk.AutoCAD.DatabaseServices;

namespace AutocadMcp.Engine;

static class Unrecorded
{
    public static void Do(Database db, Action work)
    {
        if (!db.UndoRecording) { work(); return; }
        db.DisableUndoRecording(true);
        try { work(); }
        finally { db.DisableUndoRecording(false); }
    }

    public static T Get<T>(Database db, Func<T> work)
    {
        var result = default(T)!;
        Do(db, () => { result = work(); });
        return result;
    }
}
