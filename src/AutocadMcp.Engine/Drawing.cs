using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Autodesk.AutoCAD.ApplicationServices.Core;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using AutocadMcp.Engine.Ops;
using AutocadMcp.Ir;

namespace AutocadMcp.Engine;

public static class Drawing
{
    const int Everything = 2, Named = 10;

    [DllImport(Libraries.Acdb, EntryPoint = "?undoController@AcDbDatabase@@QEBAPEAVAcDbUndoController@@XZ")] static extern nint Undo(nint database);
    [DllImport(Libraries.Acdb, EntryPoint = "?setControlFlag@AcDbImpUndoController@@UEAA?AW4ErrorStatus@Acad@@W4undoControl@AcDbUndoController@@@Z")] static extern int Keep(nint undo, int what);

    public static Database Open(string path, bool aside = true)
    {
        if (!File.Exists(path)) throw new OpError("DRAWING_NOT_FOUND", path);
        path = Reachable(path);
        var tolerance = Tolerance.Global;
        var db = Read(path, aside);
        if ((Tolerance.Global.EqualPoint, Tolerance.Global.EqualVector) == (tolerance.EqualPoint, tolerance.EqualVector)) return db;
        Tolerance.Global = tolerance;
        db.Dispose();
        return Read(path, aside);
    }

    static string Reachable(string path) => path.Length >= 260 && !path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\" + path : path;

    static Database Read(string path, bool aside)
    {
        var db = Empty(false, aside);
        db.DatabaseToBeDestroyed += (_, _) => LastFont.BecomeOurs();
        try
        {
            if (IsDxf(path)) ReadDxf(db, path);
            else if (SectionList.IsSound(path)) ReadDwg(db, path);
            else ReadMended(db, path);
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

    static void ReadDwg(Database db, string path)
    {
        db.ReadDwgFile(path, FileOpenMode.OpenForReadAndAllShare, true, null);
        db.CloseInput(true);
    }

    static void ReadMended(Database db, string path)
    {
        var copy = Path.Combine(Path.GetTempPath(), $"autocad-mcp-{Guid.NewGuid():N}.dwg");
        var origin = new Origin(db, path);
        db.DatabaseToBeDestroyed += (_, _) => origin.Dispose();
        try
        {
            SectionList.Mend(path, copy);
            ReadDwg(db, copy);
        }
        finally { File.Delete(copy); }
        Warnings.Add(SectionList.Mended(path));
    }

    public static IDisposable? Rejoin(Database document, string path)
    {
        if (SectionList.IsSound(path)) return null;
        var origin = new Origin(document, path);
        Origin.ReloadXrefs(document);
        return origin;
    }

    public static bool IsDxf(string? path) => ".dxf".Equals(Path.GetExtension(path), StringComparison.OrdinalIgnoreCase);

    public static FileStream? Hold(string? path)
    {
        try { return File.Exists(path) ? new(path, FileMode.Open, FileAccess.Read, FileShare.Read) : null; }
        catch (IOException) { return null; }
    }

    public static void ReadDxf(Database db, string path)
    {
        if (OleFrameRecords.Unreadable(path) is { } reason) throw new OpError("DRAWING_NOT_OPENED", reason);
        Apart(() =>
        {
            ObjectModules.Load();
            db.DxfIn(path, null);
        });
    }

    public static void Apart(Action work) => Within(Application.DocumentManager.MdiActiveDocument?.Database, work);

    public static void Within(Database? db, Action work)
    {
        var working = HostApplicationServices.WorkingDatabase;
        HostApplicationServices.WorkingDatabase = db ?? working;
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

    public static object Save(Database db, string path, string? draft, Action<Database> compare, Action? stillWanted)
    {
        if (File.Exists(path)) throw new OpError("OUTPUT_EXISTS", $"{path} exists; choose a new file");
        var made = draft ?? path;
        using var whole = Deadline.NotWhileSaving();
        try
        {
            var file = Reachable(made);
            Write(db, () => { if (IsDxf(path)) db.DxfOut(file, 16, DwgVersion.Current); else db.SaveAs(file, DwgVersion.Current); });
            using (var again = Open(made, IsAside(db)))
            {
                if (Difference(db, again) is { } difference) throw new OpError("SAVE_NOT_VERIFIED", $"the saved drawing reads back differently: {difference}");
                Within(again, () => compare(again));
            }
            stillWanted?.Invoke();
            if (made != path) File.Move(made, path);
        }
        catch when (File.Exists(made)) { File.Delete(made); throw; }
        using var saved = File.OpenRead(path);
        return new { path, bytes = saved.Length, sha256 = Convert.ToHexStringLower(SHA256.HashData(saved)) };
    }

    static string? Difference(Database meant, Database read)
    {
        var (was, now) = (Contents(meant), Contents(read));
        if ((was.Blocks, was.Entities.Length) == (now.Blocks, now.Entities.Length)) return null;
        var lost = was.Entities.Except(now.Entities).Take(Named).ToArray();
        return $"{now.Blocks} blocks and {now.Entities.Length} entities, not {was.Blocks} and {was.Entities.Length}{(lost.Length > 0 ? $"; AutoCAD could not read {string.Join(", ", lost)}" : "")}";
    }

    static (int Blocks, Handle[] Entities) Contents(Database db) => db.OpenAndClose<(int, Handle[])>(tr =>
    {
        var blocks = ((BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead)).Cast<ObjectId>().Select(id => (BlockTableRecord)tr.GetObject(id, OpenMode.ForRead)).Where(b => !b.IsDependent && (b.IsLayout || !b.Name.StartsWith('*'))).ToArray();
        return (blocks.Length, [.. blocks.Where(b => !b.IsFromExternalReference).SelectMany(b => b.Cast<ObjectId>()).Where(id => !id.IsEffectivelyErased).Select(id => id.Handle)]);
    });
}
