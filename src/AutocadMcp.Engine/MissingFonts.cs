using System.Drawing;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using AutocadMcp.Engine.Ops;
using AcadException = Autodesk.AutoCAD.Runtime.Exception;

namespace AutocadMcp.Engine;

static class MissingFonts
{
    static readonly RXClass Text = RXObject.GetClass(typeof(DBText)), Definition = RXObject.GetClass(typeof(AttributeDefinition)), Insert = RXObject.GetClass(typeof(BlockReference));

    public static void AlignTextsAsAutocadDoesOnOpening(Database db)
    {
        using var tr = db.TransactionManager.StartOpenCloseTransaction();
        T Read<T>(ObjectId id) where T : DBObject => (T)tr.GetObject(id, OpenMode.ForRead);
        var without = Read<TextStyleTable>(db.TextStyleTableId).Cast<ObjectId>().Where(id => IsMissing(Read<TextStyleTableRecord>(id))).ToHashSet();
        if (without.Count == 0) return;
        var model = SymbolUtilityServices.GetBlockModelSpaceId(db);
        foreach (var block in Read<BlockTable>(db.BlockTableId).Cast<ObjectId>().Select(Read<BlockTableRecord>).Where(b => !b.IsLayout || b.ObjectId == model))
            foreach (ObjectId id in block)
            {
                if (id.ObjectClass.IsDerivedFrom(Insert)) foreach (var attribute in Read<BlockReference>(id).Attributes) Align(attribute);
                else if (id.ObjectClass.IsDerivedFrom(Text) && !id.ObjectClass.IsDerivedFrom(Definition)) Align(id);
            }
        tr.Commit();

        void Align(ObjectId id)
        {
            var text = Read<DBText>(id);
            if (text.Justify == AttachmentPoint.BaseLeft || !without.Contains(text.TextStyleId)) return;
            tr.GetObject(id, OpenMode.ForWrite, false, true);
            try { text.AdjustAlignment(db); }
            catch (AcadException) { }
        }
    }

    static bool IsMissing(TextStyleTableRecord style) => !(style.Font.TypeFace is { Length: > 0 } face ? IsInstalled(face) : IsFound(style.FileName, style.Database));

    static bool IsInstalled(string face)
    {
        try { using var family = new FontFamily(face); return true; }
        catch (ArgumentException) { return false; }
    }

    static bool IsFound(string file, Database db)
    {
        var kind = Path.GetExtension(file).ToUpperInvariant() is ".TTF" or ".TTC" or ".OTF" ? FindFileHint.TrueTypeFontFile : FindFileHint.CompiledShapeFile;
        try { return HostApplicationServices.Current.FindFile(file, db, kind).Length > 0; }
        catch (AcadException) { return false; }
    }
}
