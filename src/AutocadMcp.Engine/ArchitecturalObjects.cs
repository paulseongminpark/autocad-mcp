using System.Runtime.InteropServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;

namespace AutocadMcp.Engine;

static class ArchitecturalObjects
{
    [DllImport("AecBase.dbx"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern void drawingPromoterAndInitialize(nint database, byte withTheViewOfTheWindow);

    public static void GetReady(Database aside)
    {
        if (Blocks(aside, (block, kind) => block.Cast<ObjectId>().Any(id => id.ObjectClass.IsDerivedFrom(kind))) > 0) drawingPromoterAndInitialize(aside.UnmanagedObject, 0);
    }

    public static int Attached(Database aside) => Blocks(aside, (block, _) => block.IsFromExternalReference && block.GetXrefDatabase(false) is not null);

    static int Blocks(Database aside, Func<BlockTableRecord, RXClass, bool> wanted)
    {
        if (SystemObjects.ClassDictionary["AecDbEntity"] is not RXClass kind) return 0;
        using var tr = aside.TransactionManager.StartOpenCloseTransaction();
        return ((BlockTable)tr.GetObject(aside.BlockTableId, OpenMode.ForRead)).Cast<ObjectId>().Count(id => wanted((BlockTableRecord)tr.GetObject(id, OpenMode.ForRead), kind));
    }
}
