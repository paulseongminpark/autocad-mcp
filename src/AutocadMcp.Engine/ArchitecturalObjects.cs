using System.Runtime.InteropServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using AutocadMcp.Engine.Ops;

namespace AutocadMcp.Engine;

static class ArchitecturalObjects
{
    static readonly RXClass Inserted = RXObject.GetClass(typeof(BlockReference));
    const string Settings = "AEC_VARS", Units = "AEC_VARS_DWG_SETUP";
    static bool loaded;

    [DllImport("AecBase.dbx"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern void drawingPromoterAndInitialize(nint database, byte withTheViewOfTheWindow);

    public static bool AreDrawn { get; set; }

    public static bool IsDrawn(Entity e) => AreDrawn && Kind is { } kind && e.ObjectId.ObjectClass.IsDerivedFrom(kind);

    public static ObjectId[] In(Database db) => Kind is not { } kind ? [] : Look(db, blocks => blocks.Where(b => !b.IsFromExternalReference).SelectMany(b => b.Cast<ObjectId>()).Where(id => id.ObjectClass.IsDerivedFrom(kind)).ToArray());

    public static void GetReady(Database aside)
    {
        if (!AreIn(aside) || BlocksHoldEachOther(aside)) return;
        drawingPromoterAndInitialize(aside.UnmanagedObject, 0);
        AreDrawn = !Screen.Here;
    }

    public static bool MayCome(Database aside) => Look(aside, blocks => blocks.Any(b => b.IsFromExternalReference));

    public static void Load()
    {
        if (loaded) return;
        loaded = true;
        Drawing.Apart(() =>
        {
            foreach (var module in Directory.GetFiles(Path.GetDirectoryName(typeof(Database).Assembly.Location)!, "Aec*.dbx")) SystemObjects.DynamicLinker.LoadModule(Path.GetFileName(module), false, true);
        });
    }

    public static int Attached(Database aside) => Kind is null ? 0 : Look(aside, blocks => blocks.Count(b => b.IsFromExternalReference && b.GetXrefDatabase(false) is not null));

    public static void ForgetTheirUnits(Database aside) => aside.OpenAndClose(tr =>
    {
        var named = (DBDictionary)tr.GetObject(aside.NamedObjectsDictionaryId, OpenMode.ForRead);
        if (!named.Contains(Settings)) return;
        var settings = (DBDictionary)tr.GetObject(named.GetAt(Settings), OpenMode.ForWrite);
        if (settings.Contains(Units)) tr.GetObject(settings.GetAt(Units), OpenMode.ForWrite).Erase();
    });

    static RXClass? Kind => (RXClass?)SystemObjects.ClassDictionary["AecDbEntity"];

    public static bool AreIn(Database aside) => Kind is { } kind && Look(aside, blocks => blocks.Any(b => b.Cast<ObjectId>().Any(id => id.ObjectClass.IsDerivedFrom(kind))));

    static bool BlocksHoldEachOther(Database aside) => Look(aside, blocks =>
    {
        var held = blocks.Where(b => !b.IsFromExternalReference).ToDictionary(b => b.ObjectId, b => b.Cast<ObjectId>().Where(id => id.ObjectClass.IsDerivedFrom(Inserted)).Select(BlockOf).ToHashSet());
        while (held.Where(b => !b.Value.Any(held.ContainsKey)).Select(b => b.Key).ToArray() is { Length: > 0 } ends)
            foreach (var end in ends) held.Remove(end);
        return held.Count > 0;
    });

    static ObjectId BlockOf(ObjectId insert)
    {
        using var read = insert.Read<BlockReference>();
        return read?.BlockTableRecord ?? ObjectId.Null;
    }

    static T Look<T>(Database aside, Func<IEnumerable<BlockTableRecord>, T> what) =>
        aside.OpenAndClose(tr => what(((BlockTable)tr.GetObject(aside.BlockTableId, OpenMode.ForRead)).Cast<ObjectId>().Select(id => (BlockTableRecord)tr.GetObject(id, OpenMode.ForRead))));
}
