using Autodesk.AutoCAD.DatabaseServices;
using AutocadMcp.Engine.Ops;

namespace AutocadMcp.Engine;

sealed class Origin : IDisposable
{
    static readonly Dictionary<Database, string> Known = [];

    readonly Database copy;
    readonly FileStream? original;
    readonly LentFolder beside;

    public Origin(Database copy, string path)
    {
        this.copy = copy;
        Known[copy] = Path.GetFullPath(path);
        original = Drawing.Hold(path);
        beside = new(Path.GetDirectoryName(Known[copy])!);
    }

    public static string Of(Database db, string said) => Known.GetValueOrDefault(db) ?? said;

    public static void ResolveXrefs(Database db) => WithFullPaths(db, _ => db.ResolveXrefs(false, true));

    public static void ReloadXrefs(Database db) => WithFullPaths(db, moved => { if (moved.Count > 0) db.ReloadXrefs([.. moved]); });

    static void WithFullPaths(Database db, Action<List<ObjectId>> load)
    {
        var (written, moved) = (new Dictionary<ObjectId, string>(), new List<ObjectId>());
        if (Known.TryGetValue(db, out var path)) EachXref(db, xref =>
        {
            written[xref.ObjectId] = xref.PathName;
            if (xref.XrefStatus is not (XrefStatus.Unresolved or XrefStatus.FileNotFound) || Full(xref.PathName, Path.GetDirectoryName(path)!) is not { } full) return;
            Point(xref, full);
            moved.Add(xref.ObjectId);
        });
        try { load(moved); }
        finally { if (moved.Count > 0) EachXref(db, xref => Point(xref, written.GetValueOrDefault(xref.ObjectId, xref.PathName))); }
    }

    static string? Full(string written, string folder) =>
        written.Length > 0 && !Path.IsPathFullyQualified(written) && Path.GetFullPath(written, folder) is var full && File.Exists(full) ? full : null;

    static void EachXref(Database db, Action<BlockTableRecord> act) => db.OpenAndClose(tr =>
    {
        foreach (var id in (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead))
            if ((BlockTableRecord)tr.GetObject(id, OpenMode.ForRead) is { IsFromExternalReference: true } xref) act(xref);
    });

    static void Point(BlockTableRecord xref, string path)
    {
        if (xref.PathName == path) return;
        xref.UpgradeOpen();
        xref.PathName = path;
    }

    public void Dispose()
    {
        Known.Remove(copy);
        beside.Dispose();
        original?.Dispose();
    }
}
