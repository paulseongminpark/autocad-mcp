using System.Text.Json.Nodes;

namespace AutocadMcp.Host;

public static class Membership
{
    public static readonly Tool[] Tools =
    [
        new("cad.inspect_display_membership", "Which displayed line segments belong to the target layers, through blocks and clips. Needs the full AutoCAD window.",
        [
            new("dwg", Kind.Text, "Path of the drawing.", true, Also: ["dwg_path"]),
            new("target_layers", Kind.Texts, "Layers to resolve.", true, Extra: """{"items":{"type":"string","minLength":1},"minItems":1,"uniqueItems":true}"""),
            new("geometry_scope", Kind.Text, "Accept only straight entities, or take the straight segments and count the rest as excluded.", OneOf: ["strict_layer_entities_v1", "linear_segments_v1"], Default: "strict_layer_entities_v1"),
            new("out", Kind.Text, "New folder for the result files.", Also: ["out_dir"]),
            new("timeout", Kind.Whole, "Seconds to wait.", Default: "240", Extra: """{"minimum":1}""")
        ], Inspect)
    ];

    static Task<JsonObject> Inspect(Call call) => throw new NotImplementedException();
}
