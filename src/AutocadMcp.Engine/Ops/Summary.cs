using Autodesk.AutoCAD.DatabaseServices;
using static AutocadMcp.Engine.Ops.ObjectReading;

namespace AutocadMcp.Engine.Ops;

static class Summary
{
    [Op("inspect.database.summary", "How many layers, styles, block records, layouts and model-space entities the drawing holds, and its insertion units")]
    static object Read(Job job)
    {
        var db = job.Resolved();
        int entities = 0, probes = 0;
        foreach (var id in job.ModelSpace())
        {
            using var e = id.Read<Entity>();
            if (e is null) continue;
            entities++;
            if ((e is ProxyEntity proxy ? proxy.OriginalClassName : e.GetRXClass().Name) == "AutocadMcpProbe") probes++;
        }
        return new
        {
            layers = Count(db.LayerTableId),
            linetypes = Count(db.LinetypeTableId),
            blocks = Count(db.BlockTableId),
            dimstyles = Count(db.DimStyleTableId),
            textstyles = Count(db.TextStyleTableId),
            regapps = Count(db.RegAppTableId),
            layouts = job.Open<DBDictionary>(db.LayoutDictionaryId).Count,
            named_objects = job.Open<DBDictionary>(db.NamedObjectsDictionaryId).Count,
            tilemode = db.TileMode,
            insunits = (int)db.Insunits,
            insunits_text = db.Insunits.ToString(),
            modelspace_entities = entities,
            autocad_mcp_probes = probes
        };

        int Count(ObjectId table) => job.Open<SymbolTable>(table).Cast<ObjectId>().Count();
    }
}
