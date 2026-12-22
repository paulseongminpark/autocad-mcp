using System.Text.Json.Nodes;

namespace AutocadMcp.Host;

public static class Querying
{
    static readonly Arg Ir = new("ir", Kind.Text, "Path of dwg_graph_ir.json.", true, Also: ["ir_path"]);
    static readonly Arg Handle = new("handle", Kind.Text, "Entity handle in hexadecimal.", true);

    public static readonly Tool[] Tools =
    [
        new("cad.query_entities", "Run a read-only SQL query over a drawing's IR. Tables: entities, geometry_vertices, bbox_index, layers, blocks, block_references, block_definitions, layouts, xrefs, dictionaries, xrecords and more.",
            [Ir, new("sql", Kind.Text, "A SELECT statement.", true)], Query),
        new("cad.get_entity", "One entity of a drawing's IR by handle.", [Ir, Handle], GetEntity),
        new("cad.validate_ir", "Check an IR file, a run folder or both, and report every gate.",
            [Ir with { Required = false }, new("run_dir", Kind.Text, "Folder of an inspect or patch run.")], Validate, """{"anyOf":[{"required":["ir"]},{"required":["run_dir"]}]}"""),
        new("cad.anchor_get", "Read the semantic anchor of one entity from a drawing's IR.", [Ir, Handle], AnchorGet),
        new("cad.anchor_list", "Every semantic anchor in a drawing's IR that has not been cleared.", [Ir], AnchorList)
    ];

    static Task<JsonObject> Query(Call call) => throw new NotImplementedException();
    static Task<JsonObject> GetEntity(Call call) => throw new NotImplementedException();
    static Task<JsonObject> Validate(Call call) => throw new NotImplementedException();
    static Task<JsonObject> AnchorGet(Call call) => throw new NotImplementedException();
    static Task<JsonObject> AnchorList(Call call) => throw new NotImplementedException();
}
