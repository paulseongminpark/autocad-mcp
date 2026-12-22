using Autodesk.AutoCAD.DatabaseServices;
using static AutocadMcp.Engine.Ops.ObjectReading;

namespace AutocadMcp.Engine.Ops;

static class Summary
{
    [Op("inspect.database.summary", "How many layers, block records, layouts and model-space entities the drawing holds, and its insertion units")]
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
            layers = job.Open<LayerTable>(db.LayerTableId).Cast<ObjectId>().Count(),
            blocks = job.Open<BlockTable>(db.BlockTableId).Cast<ObjectId>().Count(),
            layouts = job.Open<DBDictionary>(db.LayoutDictionaryId).Count,
            insunits = (int)db.Insunits,
            modelspace_entities = entities,
            autocad_mcp_probes = probes
        };
    }
}
