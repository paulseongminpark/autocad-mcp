using System.Text.Json.Nodes;

namespace AutocadMcp.Host;

public static class Reading
{
    public static readonly Tool[] Tools =
    [
        new("cad.inspect_drawing", "Read a DWG into dwg_graph_ir.json in the output folder. The drawing is opened read-only and never copied or changed. The result names the file; query it with cad.query_entities.",
        [
            new("dwg", Kind.Text, "Path of the drawing.", true, Also: ["dwg_path"]),
            new("out", Kind.Text, "Folder for the result files.", true, Also: ["out_dir"]),
            new("mode", Kind.Text, "graph, extract or rich. rich also reads symbol tables, blocks, layouts, xrefs, dictionaries and xrecords.", Default: "graph"),
            new("include_rich", Kind.Flag, "Same as mode rich.", Default: "false")
        ], Inspect)
    ];

    static Task<JsonObject> Inspect(Call call) => throw new NotImplementedException();
}
