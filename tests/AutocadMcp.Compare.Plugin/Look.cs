using System.Text.Json;
using Autodesk.AutoCAD.ApplicationServices.Core;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;

[assembly: CommandClass(typeof(AutocadMcp.Compare.Look))]

namespace AutocadMcp.Compare;

public static class Look
{
    [CommandMethod("COMPARE_LOOK", CommandFlags.Modal)]
    public static void Drawings()
    {
        foreach (var path in File.ReadLines((string)Application.DocumentManager.MdiActiveDocument.GetLispSymbol("COMPARE_LIST")).Where(File.Exists))
        {
            using var db = new Database(false, true);
            db.ReadDwgFile(path, FileOpenMode.OpenForReadAndAllShare, true, null);
            using var tr = db.TransactionManager.StartOpenCloseTransaction();
            var seen = new List<object>();
            var spaces = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            Walk(spaces[BlockTableRecord.ModelSpace], "");
            Walk(spaces[BlockTableRecord.PaperSpace], "");
            File.WriteAllBytes($"{path}.look.json", JsonSerializer.SerializeToUtf8Bytes(seen));

            void Walk(ObjectId block, string depth)
            {
                foreach (var id in (BlockTableRecord)tr.GetObject(block, OpenMode.ForRead))
                {
                    var entity = tr.GetObject(id, OpenMode.ForRead);
                    Tell(id, depth);
                    if (entity is BlockReference placed) foreach (ObjectId attribute in placed.AttributeCollection) Tell(attribute, depth);
                    var inside = entity switch { BlockReference insert => insert.BlockTableRecord, Dimension measure => measure.DimBlockId, _ => ObjectId.Null };
                    if (!inside.IsNull) Walk(inside, depth + " ");
                }
            }

            void Tell(ObjectId id, string depth) => seen.Add(new { pad = depth.Length == 0 ? id.Handle.ToString() : depth, dxf = Watch.Groups(id) });
        }
    }
}
