using System.Text.Json.Nodes;

namespace AutocadMcp.Host;

public static class Comparing
{
    public static readonly Tool[] Tools =
    [
        new("cad.diff_before_after", "What changed between two drawings' IRs: added, removed and modified entities, layers and blocks.",
        [
            new("pre_ir", Kind.Text, "Path of dwg_graph_ir.json before.", true, Also: ["pre_ir_path", "pre"]),
            new("post_ir", Kind.Text, "Path of dwg_graph_ir.json after.", true, Also: ["post_ir_path", "post"]),
            new("out", Kind.Text, "Folder to write cad_diff.json to.")
        ], Diff),
        new("cad.visual_report", "Draw a drawing's IR as a picture. Says so when a kind cannot be drawn.",
        [
            new("source_ref", Kind.Text, "Path of dwg_graph_ir.json.", true, Also: ["source", "ir", "dwg"]),
            new("kind", Kind.Text, "png, jpg, svg, pdf or diff_overlay.", Default: "png"),
            new("artifact_id", Kind.Text, "Name of the picture."),
            new("out_dir", Kind.Text, "Folder for the picture."),
            new("route", Kind.Text, "Force one way of drawing.")
        ], Draw)
    ];

    static Task<JsonObject> Diff(Call call) => throw new NotImplementedException();
    static Task<JsonObject> Draw(Call call) => throw new NotImplementedException();
}
