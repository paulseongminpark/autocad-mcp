using System.Text.Json.Nodes;

namespace AutocadMcp.Host;

public static class Operating
{
    public static readonly Tool[] Tools =
    [
        new("cad.run_operation", "Run any implemented operation. Reads open the drawing read-only; writes save a new drawing and never touch the original. See cad.registry_explain for an operation's arguments.",
        [
            new("op_id", Kind.Text, "Operation id, for example inspect.layers.", true, Also: ["operation", "id"]),
            new("dwg", Kind.Text, "Path of the drawing.", Also: ["dwg_path"]),
            new("out", Kind.Text, "Folder for the result files.", Also: ["out_dir"]),
            new("write_mode", Kind.Text, "read, write_copy or live_edit. write_original is always refused."),
            new("args", Kind.Object, "Arguments of the operation.")
        ], Run),
        new("cad.live_status", "Whether a running AutoCAD window is attached.", [], Live)
    ];

    static Task<JsonObject> Run(Call call) => throw new NotImplementedException();
    static Task<JsonObject> Live(Call call) => throw new NotImplementedException();
}
