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

    public static void ReadDxf(Database db, string path)
    {
        var working = HostApplicationServices.WorkingDatabase;
        HostApplicationServices.WorkingDatabase = Application.DocumentManager.MdiActiveDocument?.Database ?? working;
        try { db.DxfIn(path, null); }
        finally { HostApplicationServices.WorkingDatabase = working; }
    }

    public static object Save(Database db, string path)
    {
        if (File.Exists(path)) throw new OpError("OUTPUT_EXISTS", $"{path} exists; choose a new file");
        var made = Path.Combine(Path.GetDirectoryName(path)!, $"~{Guid.NewGuid():N}.dwg");
        db.UpdateExt(true);
        db.SaveAs(made, db.OriginalFileVersion is DwgVersion.Unknown or DwgVersion.MC0To0 ? DwgVersion.Current : db.OriginalFileVersion);
        using (var again = Open(made))
            if (Contents(again) != Contents(db)) throw new OpError("SAVE_NOT_VERIFIED", $"{made} reads back differently: {Contents(again)}, not {Contents(db)}");
        File.Move(made, path);
        using var file = File.OpenRead(path);
        return new { path, bytes = file.Length, sha256 = Convert.ToHexStringLower(SHA256.HashData(file)) };
    }

    static (int Blocks, int Entities) Contents(Database db)
    {
        using var tr = db.TransactionManager.StartOpenCloseTransaction();
        var blocks = ((BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead)).Cast<ObjectId>().Select(id => (BlockTableRecord)tr.GetObject(id, OpenMode.ForRead)).ToArray();
        return (blocks.Length, blocks.Sum(b => b.Cast<ObjectId>().Count()));
    }
}
