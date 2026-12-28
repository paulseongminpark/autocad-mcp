using Autodesk.AutoCAD.DatabaseServices;

namespace AutocadMcp.Engine.Ops;

static class Xdata
{
    [Op("write.regapp.register", "Register an application name for xdata", Writes = true)]
    static object RegisterApp(Job job, [Also("regapp")] string app = "AUTOCAD_MCP")
    {
        if (app.Length == 0) app = "AUTOCAD_MCP";
        return Tables.Attempt(() => Register(job, app), status => new { registered = status == 0, errorstatus = status, regapp = app });
    }

    [Op("write.xdata.set", "Store a text as drawing-level xdata, on the engine's own dictionary", Writes = true)]
    static object SetDrawing(Job job, string app, string value = "") =>
        Tables.Attempt(() => Store(job, () => Dictionaries.Named(job, Dictionaries.Own, true)!, app, value), status => new { written = status == 0, errorstatus = status, app, value });

    [Op("write.entity.set_xdata", "Store a text as xdata of one object", Writes = true)]
    static object SetObject(Job job, [Also("object_handle")] string handle, string app, string value = "")
    {
        var target = Objects.Writable(job, handle);
        return Tables.Attempt(() => Store(job, () => target, app, value), status => new { handle = target.Handle, app, value, xdata_set = status == 0, staged_rolled_back = false, errorstatus = status });
    }

    [Op("inspect.xdata.get", "Read the text stored as drawing-level xdata")]
    static object GetDrawing(Job job, string app)
    {
        Tables.Given(app);
        using var data = Dictionaries.Named(job, Dictionaries.Own)?.GetXDataForApplication(app);
        var text = data?.Cast<TypedValue>().FirstOrDefault(v => v.TypeCode == (int)DxfCode.ExtendedDataAsciiString).Value as string;
        return new { found = text is not null, app, value = text ?? "" };
    }

    [Op("inspect.entity.get_xdata", "Xdata of one object, grouped by application")]
    static object GetObject(Job job, [Also("object_handle")] string handle = "", string? regapp = null)
    {
        var target = job.Open<DBObject>(Objects.Required(job, handle));
        var filter = regapp is { Length: > 0 } ? regapp : null;
        var blocks = Values.ByApp(Of(target, filter));
        return new
        {
            handle = target.Handle,
            @class = target.GetRXClass().Name,
            regapp_filter = filter,
            xdata_present = blocks.Count > 0,
            block_count = blocks.Count,
            item_count = blocks.Sum(b => b.Rows.Count),
            xdata = Shape(blocks)
        };
    }

    public static TypedValue[] Of(DBObject target, string? app = null)
    {
        using var data = app is null ? target.XData : target.GetXDataForApplication(app);
        var all = data?.AsArray() ?? [];
        if (target is Viewport) OrderFrozenLayers(all, target.Database);
        return all;
    }

    static void OrderFrozenLayers(TypedValue[] data, Database db)
    {
        using var layers = db.LayerTableId.Read<LayerTable>()!;
        for (int start = 0, end; start < data.Length; start = end + 1)
        {
            for (end = start; end < data.Length && data[end].TypeCode == (short)DxfCode.ExtendedDataLayerName;) end++;
            data[start..end].OrderBy(v => layers.Has((string)v.Value) ? layers[(string)v.Value].Handle.Value : long.MaxValue).ToArray().CopyTo(data, start);
        }
    }

    public static object[] Blocks(DBObject target) => Shape(Values.ByApp(Of(target)));

    static object[] Shape(List<(string App, List<object> Rows)> blocks) => [.. blocks.Select(b => new { app = b.App, rows = b.Rows })];

    public static void Register(Job job, string app)
    {
        var table = job.Open<RegAppTable>(job.Db.RegAppTableId);
        if (table.Has(Tables.Given(app))) return;
        var record = new RegAppTableRecord { Name = app };
        table.UpgradeOpen();
        table.Add(record);
        job.Tr.AddNewlyCreatedDBObject(record, true);
    }

    static void Store(Job job, Func<DBObject> target, string app, string value)
    {
        Register(job, app);
        using var data = new ResultBuffer(new((int)DxfCode.ExtendedDataRegAppName, app), new((int)DxfCode.ExtendedDataAsciiString, value));
        target().XData = data;
    }
}
