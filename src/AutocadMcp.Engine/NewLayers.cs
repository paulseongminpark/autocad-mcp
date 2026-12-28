using Autodesk.AutoCAD.DatabaseServices;
using AutocadMcp.Engine.Ops;

namespace AutocadMcp.Engine;

static class NewLayers
{
    public static void Bring(Database db, Action insert)
    {
        if (Drawing.IsAside(db))
        {
            insert();
            return;
        }
        var known = In(db);
        insert();
        LetTheScreenKnow(db, In(db).Except(known));
    }

    static void LetTheScreenKnow(Database db, IEnumerable<ObjectId> layers) => db.OpenAndClose(tr =>
    {
        foreach (var id in layers)
        {
            var layer = (LayerTableRecord)tr.GetObject(id, OpenMode.ForWrite);
            layer.IsOff = layer.IsOff;
        }
    });

    static ObjectId[] In(Database db) => db.OpenAndClose<ObjectId[]>(tr => [.. ((LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead)).Cast<ObjectId>()]);
}
