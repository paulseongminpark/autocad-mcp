using System.ComponentModel;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace AutocadMcp.Engine.Ops;

static class AnnotationTables
{
    [Op("write.entity.table", "Create a table whose cells hold the text, numbered row,column", Writes = true)]
    static object Create(Job job, Point3d position, [Description("cell text; each cell gets ' row,column' appended when there is more than one cell")] string text = "", int rows = 2, int columns = 2, double rowHeight = 3, double columnWidth = 15, double textHeight = 2.5, string layer = "")
    {
        if (rows < 1 || columns < 1) throw new OpError("INVALID_ARGUMENT", "rows and columns must be at least 1");
        var sized = Annotations.Given(textHeight, "text_height");
        var content = text.Length > 0 ? text : "AutocadMcp";
        var table = new Table();
        table.SetDatabaseDefaults(job.Db);
        if (!job.Db.Tablestyle.IsNull) table.TableStyle = job.Db.Tablestyle;
        table.Position = position;
        Annotations.Must("TABLE_BUILD_FAILED", () =>
        {
            table.SetSize(rows, columns);
            table.SetRowHeight(rowHeight);
            table.SetColumnWidth(columnWidth);
            for (var row = 0; row < rows; row++)
                for (var column = 0; column < columns; column++)
                {
                    table.SetTextString(row, column, rows * columns > 1 ? $"{content} {row + 1},{column + 1}" : content);
                    if (sized) table.SetTextHeight(row, column, textHeight);
                }
            table.GenerateLayout();
        });
        var report = job.Created(table, layer, new { rows, columns });
        table.RecomputeTableBlock(true);
        foreach (var id in job.Open<BlockTableRecord>(table.BlockTableRecord)) Annotations.Measure(job.Open<DBObject>(id));
        return report;
    }
}
