using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Autodesk.AutoCAD.ApplicationServices.Core;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using AutocadMcp.Engine.Ops;

namespace AutocadMcp.Engine;

public static class Drawing
{
    const int Everything = 2;

    [DllImport(Libraries.Acdb, EntryPoint = "?undoController@AcDbDatabase@@QEBAPEAVAcDbUndoController@@XZ")] static extern nint Undo(nint database);
    [DllImport(Libraries.Acdb, EntryPoint = "?setControlFlag@AcDbImpUndoController@@UEAA?AW4ErrorStatus@Acad@@W4undoControl@AcDbUndoController@@@Z")] static extern int Keep(nint undo, int what);

    public static Database Open(string path, bool aside = true)
    {
        if (!File.Exists(path)) throw new OpError("DRAWING_NOT_FOUND", path);
        if (path.Length >= 260 && !path.StartsWith(@"\\", StringComparison.Ordinal)) path = @"\\?\" + path;
        var tolerance = Tolerance.Global;
        var db = Read(path, aside);
        if ((Tolerance.Global.EqualPoint, Tolerance.Global.EqualVector) == (tolerance.EqualPoint, tolerance.EqualVector)) return db;
        Tolerance.Global = tolerance;
        db.Dispose();
        return Read(path, aside);
    }

    static Database Read(string path, bool aside)
    {
        var db = Empty(false, aside);
        db.DatabaseToBeDestroyed += (_, _) => LastFont.BecomeOurs();
        try
        {
            if (IsDxf(path)) ReadDxf(db, path);
            else { db.ReadDwgFile(path, FileOpenMode.OpenForReadAndAllShare, true, null); db.CloseInput(true); }
            db.DisableUndoRecording(false);
            Interop.Check(Keep(Undo(db.UnmanagedObject), Everything));
            return db;
        }
        catch (Autodesk.AutoCAD.Runtime.Exception) when (aside && IsDxf(path) && BlockClips.AreIn(path))
        {
            db.Dispose();
            throw BlockClips.NeedsDocument();
        }
        catch { db.Dispose(); throw; }
    }

#pragma warning disable RS0030
    public static Database Empty(bool furnished = true, bool aside = true) => new(furnished, aside);

    public static Database Copy(Database source, ObjectIdCollection? only) => only is null ? source.Wblock() : source.Wblock(only, Point3d.Origin);
#pragma warning restore RS0030

    public static bool IsAside(Database db) => db != Application.DocumentManager.MdiActiveDocument?.Database;

    static bool IsDxf(string path) => Path.GetExtension(path).Equals(".dxf", StringComparison.OrdinalIgnoreCase);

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
        if (IsAside(db))
        {
            BlockClips.NeedAll(db);
            db.UpdateExt(false);
        }
        Apart(write);
    }

    public static object Save(Database db, string path, string? draft)
    {
        if (File.Exists(path)) throw new OpError("OUTPUT_EXISTS", $"{path} exists; choose a new file");
        var made = draft ?? path;
        Write(db, () => { if (IsDxf(path)) db.DxfOut(made, 16, DwgVersion.Current); else db.SaveAs(made, DwgVersion.Current); });
        using (var again = Open(made, IsAside(db)))
            if (Contents(again) != Contents(db)) throw new OpError("SAVE_NOT_VERIFIED", $"{made} reads back differently: {Contents(again)}, not {Contents(db)}");
        if (made != path) File.Move(made, path);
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
