using System.Security.Cryptography;
using Autodesk.AutoCAD.ApplicationServices.Core;
using Autodesk.AutoCAD.DatabaseServices;

namespace AutocadMcp.Engine;

public static class Drawing
{
    public static Database Open(string path)
    {
        if (!File.Exists(path)) throw new OpError("DRAWING_NOT_FOUND", path);
        var db = new Database(false, true);
        try
        {
            if (Path.GetExtension(path).Equals(".dxf", StringComparison.OrdinalIgnoreCase)) ReadDxf(db, path);
            else { db.ReadDwgFile(path, FileOpenMode.OpenForReadAndAllShare, true, null); db.CloseInput(true); }
            db.DisableUndoRecording(false);
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    public static FileStream? Hold(string? path)
    {
        try { return File.Exists(path) ? new(path, FileMode.Open, FileAccess.Read, FileShare.Read) : null; }
        catch (IOException) { return null; }
    }

    public static void ReadDxf(Database db, string path) => Apart(() => db.DxfIn(path, null));

    public static void Apart(Action work)
    {
        var working = HostApplicationServices.WorkingDatabase;
        HostApplicationServices.WorkingDatabase = Application.DocumentManager.MdiActiveDocument?.Database ?? working;
        try { work(); }
        finally { HostApplicationServices.WorkingDatabase = working; }
    }

    public static void Write(Database db, Action write)
    {
        if (db != Application.DocumentManager.MdiActiveDocument?.Database) db.UpdateExt(false);
        Apart(write);
    }

    public static object Save(Database db, string path)
    {
        if (File.Exists(path)) throw new OpError("OUTPUT_EXISTS", $"{path} exists; choose a new file");
        var made = Path.Combine(Path.GetDirectoryName(path)!, $"~{Guid.NewGuid():N}.dwg");
        Write(db, () => db.SaveAs(made, DwgVersion.Current));
        using (var again = Open(made))
            if (Contents(again) != Contents(db)) throw new OpError("SAVE_NOT_VERIFIED", $"{made} reads back differently: {Contents(again)}, not {Contents(db)}");
        File.Move(made, path);
        using var file = File.OpenRead(path);
        return new { path, bytes = file.Length, sha256 = Convert.ToHexStringLower(SHA256.HashData(file)) };
    }

    static (int Blocks, int Entities) Contents(Database db)
    {
        using var tr = db.TransactionManager.StartOpenCloseTransaction();
        var blocks = ((BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead)).Cast<ObjectId>().Select(id => (BlockTableRecord)tr.GetObject(id, OpenMode.ForRead)).Where(b => !b.IsDependent && !b.IsAnonymous).ToArray();
        return (blocks.Length, blocks.Where(b => !b.IsFromExternalReference).Sum(b => b.Cast<ObjectId>().Count()));
    }
}
