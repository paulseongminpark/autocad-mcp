using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using AutocadMcp.Engine.Ops;

namespace AutocadMcp.Engine;

static class CurtainWalls
{
    const string Grid = "AecDbGridAssembly", Hook = "AecDbAnchorEntToGridAssembly";
    static readonly string[] SmallestFirst = ["AecDbWindowAssembly", "AecDbCurtainWallUnit", "AecDbCurtainWallLayout"];

    public static void GoneBeforeTheirParts(Database db, Action insert)
    {
        List<ObjectId> came = [];
        void Note(object sender, ObjectEventArgs e) => came.Add(e.DBObject.ObjectId);
        db.ObjectAppended += Note;
        try { insert(); }
        finally { db.ObjectAppended -= Note; }
        if (SystemObjects.ClassDictionary[Grid] is not RXClass grid) return;
        var parts = PartsFirst([.. came.Where(id => !id.IsErased)], grid);
        Unrecorded.Do(db, () => Erase(parts, true));
        Erase(parts, false);
    }

    static ObjectId[] PartsFirst(ObjectId[] came, RXClass grid)
    {
        var hung = came.Where(id => id.ObjectClass.Name == Hook).Select(OwnerOf).Where(id => !id.IsNull).ToHashSet();
        return [.. came.Where(id => hung.Contains(id) || id.ObjectClass.IsDerivedFrom(grid)).Distinct()
            .OrderBy(id => !id.ObjectClass.IsDerivedFrom(grid) ? 0 : hung.Contains(id) ? 1 : 2)
            .ThenBy(id => Array.IndexOf(SmallestFirst, id.ObjectClass.Name))];
    }

    static ObjectId OwnerOf(ObjectId hook)
    {
        using var read = hook.Read<DBObject>();
        return read?.OwnerId ?? ObjectId.Null;
    }

    static void Erase(ObjectId[] things, bool gone)
    {
        foreach (var id in things)
        {
            using var one = id.Open(OpenMode.ForWrite, true, true);
            one.Erase(gone);
        }
    }
}
