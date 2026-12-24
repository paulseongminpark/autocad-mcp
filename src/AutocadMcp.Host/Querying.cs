using System.Text.Json;
using System.Text.Json.Nodes;
using AutocadMcp.Ir;

namespace AutocadMcp.Host;

public static class Querying
{
    static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);
    static readonly Arg IrArg = new("ir", Kind.Text, "Path of dwg_graph_ir.json.", true, Also: ["ir_path"]);
    static readonly Arg Handle = new("handle", Kind.Text, "Entity handle in hexadecimal.", true);

    public static readonly Tool[] Tools =
    [
        new("cad.query_entities", "Run a read-only SQL query over a drawing's IR. Tables: entities, geometry_vertices, bbox_index, layers, blocks, block_references, block_definitions, layouts, xrefs, dictionaries, xrecords and more.",
            [IrArg, new("sql", Kind.Text, "A SELECT statement.", true)], Query),
        new("cad.get_entity", "One entity of a drawing's IR by handle.", [IrArg, Handle], GetEntity),
        new("cad.validate_ir", "Check an IR file, a run folder, a patch or a diff, and report every gate.",
            [IrArg with { Required = false }, new("run_dir", Kind.Text, "Folder of an inspect or patch run."), new("patch", Kind.Text, "Path of a patch."), new("diff", Kind.Text, "Path of a diff.")], Validate,
            """{"anyOf":[{"required":["ir"]},{"required":["run_dir"]},{"required":["patch"]},{"required":["diff"]}]}"""),
        new("cad.anchor_get", "Read the semantic anchor of one entity from a drawing's IR.", [IrArg, Handle], AnchorGet),
        new("cad.anchor_list", "Every semantic anchor in a drawing's IR that has not been cleared.", [IrArg], AnchorList)
    ];

    static Task<JsonObject> Query(Call call)
    {
        var (ir, sql) = (call.Text("ir"), call.Text("sql"));
        return Task.Run(() => Stored(Answer("cadctl.query.v1"), ir, (answer, store) =>
        {
            var found = store.Query(sql, [], Limit, call.Stop);
            answer["status"] = "ok";
            answer["store"] = store.Report.DeepClone();
            return Fill(answer, found);
        }), call.Stop);
    }

    static Task<JsonObject> GetEntity(Call call)
    {
        var (ir, handle) = (call.Text("ir"), call.Text("handle"));
        var header = Answer("cadctl.get_entity.v1");
        header["handle"] = handle;
        return Task.Run(() => Stored(header, ir, (answer, store) =>
        {
            var found = store.Query("SELECT * FROM entities WHERE handle = ?1", [handle], Limit, call.Stop);
            answer["status"] = found.Rows.Count > 0 ? "ok" : "not_found";
            answer["store"] = store.Report.DeepClone();
            if (found.Rows.Count == 0) answer["reason"] = "no entity with this handle in the IR";
            return Fill(answer, found);
        }), call.Stop);
    }

    static Task<JsonObject> Validate(Call call)
    {
        string? Asked(string name) => call.Has(name) ? call.Text(name) : null;
        var home = call.Services.Home;
        var input = new CheckInput(home.Registry, home.DiffSchema) { Ir = Asked("ir"), RunDir = Asked("run_dir"), Patch = Asked("patch"), Diff = Asked("diff") };
        if ((input.Ir ?? input.RunDir ?? input.Patch ?? input.Diff) is null) throw new BadCall("provide at least one of: ir, run_dir, patch, diff");
        return Task.Run(() => Check.Report(input), call.Stop);
    }

    static Task<JsonObject> AnchorGet(Call call)
    {
        var (ir, handle) = (call.Text("ir"), call.Text("handle"));
        return Task.Run(() => Anchored("cadctl.anchor_get.v1", ir, root => Anchors.Get(root, handle)), call.Stop);
    }

    static Task<JsonObject> AnchorList(Call call)
    {
        var ir = call.Text("ir");
        return Task.Run(() => Anchored("cadctl.anchor_list.v1", ir, Anchors.List), call.Stop);
    }

    static JsonObject Answer(string schema) => new() { ["schema"] = Names.Of(schema) };

    static JsonObject Refuse(JsonObject answer, string status, string reason)
    {
        answer["status"] = status;
        answer["reason"] = reason;
        return answer;
    }

    static JsonObject Fill(JsonObject answer, QueryRows found)
    {
        answer["columns"] = found.Columns;
        answer["row_count"] = found.Rows.Count;
        answer["rows"] = found.Rows;
        return answer;
    }

    static bool IsDrawing(string path) => Path.GetExtension(path).ToLowerInvariant() is ".dwg" or ".dxf";

    static JsonObject Stored(JsonObject answer, string ir, Func<JsonObject, Store, JsonObject> ask)
    {
        if (!File.Exists(ir)) return Refuse(answer, "blocked", $"IR file not found: {ir}");
        if (IsDrawing(ir)) return Refuse(answer, "error", $"{ir} is a drawing; cad.inspect_drawing makes its dwg_graph_ir.json, and that is what can be asked");
        Store store;
        try { store = Store.Of(ir); }
        catch (Exception e) when (e is not OperationCanceledException) { return Refuse(answer, "error", $"failed to read IR into the store: {e.Message}"); }
        using (store)
        {
            answer["db_path"] = store.Location;
            try { return ask(answer, store); }
            catch (SqlFailure e) { return Refuse(answer, "error", e.Message); }
        }
    }

    static JsonObject Anchored(string schema, string ir, Func<JsonElement, JsonObject> read)
    {
        var header = Answer(schema);
        if (!File.Exists(ir)) return Refuse(header, "blocked", $"IR file not found: {ir}");
        if (IsDrawing(ir)) return Refuse(header, "error", $"{ir} is a drawing; cad.inspect_drawing makes its dwg_graph_ir.json, and that is what holds anchors");
        try
        {
            using var document = Json.Open(ir);
            if (document.RootElement.ValueKind is not JsonValueKind.Object) return Refuse(header, "error", "failed to read IR: not a JSON object");
            var answer = read(document.RootElement);
            answer.Insert(0, "schema", Names.Of(schema));
            return answer;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return Refuse(header, "error", $"failed to read IR: {e.Message}"); }
    }
}
