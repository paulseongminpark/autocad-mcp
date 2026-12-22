using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.GraphicsInterface;
using Material = Autodesk.AutoCAD.DatabaseServices.Material;

namespace AutocadMcp.Engine.Ops;

static class Materials
{
    [Op("inspect.material.enumerate", "List the materials of the drawing")]
    static object List(Job job) => Entries(job, "ACAD_MATERIAL");

    [Op("inspect.visualstyle.enumerate", "List the visual styles of the drawing")]
    static object VisualStyles(Job job) => Entries(job, "ACAD_VISUALSTYLE");

    static object Entries(Job job, string name)
    {
        var root = job.Open<DBDictionary>(job.Db.NamedObjectsDictionaryId);
        if (!root.Contains(name)) throw new OpError("DICT_NOT_FOUND", $"named dictionary '{name}' is not present");
        var dictionary = job.Tr.GetObject(root.GetAt(name), OpenMode.ForRead) as DBDictionary
            ?? throw new OpError("DICT_OPEN_FAILED", $"'{name}' is not a dictionary");
        var entries = new List<object>();
        var xrecords = new List<object>();
        foreach (var entry in dictionary)
        {
            var record = job.Tr.GetObject(entry.Value, OpenMode.ForRead) as Xrecord;
            entries.Add(new { key = entry.Key, value_handle = entry.Value, class_name = entry.Value.ObjectClass.Name, is_xrecord = record is not null });
            if (record is null) continue;
            var items = Values.Items(record.Data);
            xrecords.Add(new { handle = entry.Value, owner_handle = dictionary.ObjectId, key = entry.Key, item_count = items.Length, items });
        }
        return new { dictionary = name, handle = dictionary.ObjectId, entry_count = entries.Count, xrecord_count = xrecords.Count, entries, xrecords };
    }

    [Op("inspect.material.properties", "Colors, gloss, opacity and xdata of one material; visual styles give common data and xdata")]
    static object Properties(Job job, string handle = "")
    {
        if (handle.Length == 0) throw new OpError("MISSING_HANDLE", "handle is required");
        var found = job.Tr.GetObject(job.Id(handle, "HANDLE_NOT_FOUND"), OpenMode.ForRead);
        if (found is not (Material or DBVisualStyle))
            throw new OpError("INVALID_CLASS", $"expected AcDbMaterial or AcDbVisualStyle, got {found.GetRXClass().Name}");
        var report = Values.Common(found);
        report["kind"] = found is Material ? "material" : "visual_style";
        if (found is Material m)
            report.With(new
            {
                name = m.Name,
                description = m.Description,
                ambient = Tint(m.Ambient),
                diffuse = Tint(m.Diffuse.Color),
                specular = Tint(m.Specular.Color),
                gloss = m.Specular.Gloss,
                opacity = m.Opacity.Percentage,
                mode = (int)m.Mode,
                channel_flags = (int)m.ChannelFlags,
                illumination_model = (int)m.IlluminationModel
            });
        using var data = found.XData;
        var blocks = Values.ByApp(data);
        return report.With(new
        {
            xdata_present = blocks.Count > 0,
            xdata_block_count = blocks.Count,
            xdata_item_count = blocks.Sum(b => b.Rows.Count),
            xdata = blocks.Select(b => new { app = b.App, rows = b.Rows }).ToArray()
        });
    }

    static Dictionary<string, object?> Tint(MaterialColor tint)
    {
        var report = new Dictionary<string, object?> { ["method"] = tint.Method == Method.Override ? "override" : "inherit", ["factor"] = tint.Factor };
        var color = tint.Color;
        if (color.ColorMethod == ColorMethod.ByColor) report["rgb"] = new int[] { color.Red, color.Green, color.Blue };
        return report;
    }
}
