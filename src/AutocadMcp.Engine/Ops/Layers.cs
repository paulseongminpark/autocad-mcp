using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;

namespace AutocadMcp.Engine.Ops;

static class Layers
{
    const string Default = "AUTOCAD_MCP_P2";

    [Op("write.layer.create", "Create a layer, or change only the given properties of an existing one", Writes = true)]
    static object Create(Job job, string name = Default, short colorIndex = 0, string linetype = "", int? lineweight = null, bool? plottable = null, bool? frozen = null, bool? off = null, bool? locked = null)
    {
        var problem = "";
        return Tables.Upsert<LayerTableRecord>(job, job.Db.LayerTableId, name, Default, "layers_after", (layer, created) =>
        {
            if (colorIndex > 0 || created) layer.Color = Color.FromColorIndex(ColorMethod.ByAci, colorIndex > 0 ? colorIndex : (short)7);
            if (linetype.Length > 0)
                if (Tables.Linetype(job, linetype) is { IsNull: false } id) layer.LinetypeObjectId = id;
                else problem = $"linetype '{linetype}' not found and could not be loaded from acad.lin";
            if (lineweight is { } weight) layer.LineWeight = (LineWeight)weight;
            if (plottable is { } plots) layer.IsPlottable = plots;
            if (frozen is true && layer.ObjectId == job.Db.Clayer) throw new OpError("INVALID_ARGUMENT", $"'{name}' is the current layer and cannot be frozen");
            if (frozen is { } freezes && freezes != layer.IsFrozen) layer.IsFrozen = freezes;
            if (off is { } hides) layer.IsOff = hides;
            if (locked is { } locks) layer.IsLocked = locks;
        }).With(new { linetype_error = problem });
    }

    [Op("inspect.layers", "Layer names with their on/off, freeze, lock state and color")]
    static object List(Job job)
    {
        var records = Records(job).Select(l => new { name = l.Name, off = l.IsOff, frozen = l.IsFrozen, locked = l.IsLocked, color = l.Color.ColorIndex }).ToArray();
        return new { layers = records.Length, records };
    }

    [Op("inspect.symboltable.layers", "Every layer record with its handle and properties, and an optional lookup by name")]
    static object Table(Job job, string name = "")
    {
        var records = Records(job).Select(l => new
        {
            handle = l.Handle,
            name = l.Name,
            color_index = l.Color.ColorIndex,
            linetype = job.Open<LinetypeTableRecord>(l.LinetypeObjectId).Name,
            lineweight = (int)l.LineWeight,
            frozen = l.IsFrozen,
            off = l.IsOff,
            locked = l.IsLocked,
            plottable = l.IsPlottable,
            is_xref_dependent = l.IsDependent
        }).ToArray();
        return new { count = records.Length, records, lookup = Tables.Lookup(job, job.Db.LayerTableId, name) };
    }

    static IEnumerable<LayerTableRecord> Records(Job job) => job.Open<LayerTable>(job.Db.LayerTableId).Cast<ObjectId>().Select(id => job.Open<LayerTableRecord>(id));
}
