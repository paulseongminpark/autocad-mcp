using System.Security.Cryptography;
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
            if (Path.GetExtension(path).Equals(".dxf", StringComparison.OrdinalIgnoreCase)) db.DxfIn(path, null);
            else { db.ReadDwgFile(path, FileOpenMode.OpenForReadAndAllShare, true, null); db.CloseInput(true); }
            db.DisableUndoRecording(false);
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    public static object Save(Database db, string path)
    {
        if (File.Exists(path)) throw new OpError("OUTPUT_EXISTS", $"{path} exists; choose a new file");
        db.UpdateExt(true);
        db.SaveAs(path, db.OriginalFileVersion is DwgVersion.Unknown or DwgVersion.MC0To0 ? DwgVersion.Current : db.OriginalFileVersion);
        using var file = File.OpenRead(path);
        return new { path, bytes = file.Length, sha256 = Convert.ToHexStringLower(SHA256.HashData(file)) };
    }
}
