using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.DatabaseServices.Filters;
using Autodesk.AutoCAD.Runtime;

namespace AutocadMcp.Engine.Ops;

static class BlockClips
{
    static readonly RXClass Insert = RXObject.GetClass(typeof(BlockReference));

    extension(ObjectId id)
    {
        public SpatialFilter? ReadClip()
        {
            var found = id.Read<SpatialFilter>();
            return found is null && !id.IsNull && Drawing.IsAside(id.Database) ? throw NeedsDocument() : found;
        }
    }

    extension(BlockReference insert)
    {
        public SpatialFilter? ReadClip()
        {
            using var extension = insert.ExtensionDictionary.Read<DBDictionary>();
            using var filters = extension.Child<DBDictionary>("ACAD_FILTER");
            return filters?.Contains("SPATIAL") == true ? filters.GetAt("SPATIAL").ReadClip() : null;
        }
    }

    public static OpError NeedsDocument() => new(OpError.DocumentRequired, "a block in this drawing has a clip that AutoCAD reads only from an open document");

    public static bool AreIn(string dxf) => File.ReadAllBytes(dxf).AsSpan().IndexOf("AcDbFilter"u8) >= 0;

    public static void NeedAll(Database db)
    {
        using var table = db.BlockTableId.Read<BlockTable>()!;
        foreach (var id in table)
        {
            using var block = id.Read<BlockTableRecord>()!;
            foreach (var entity in block)
                if (entity.ObjectClass.IsDerivedFrom(Insert))
                    using (var insert = entity.Read<BlockReference>())
                    using (insert?.ReadClip()) { }
        }
    }
}
