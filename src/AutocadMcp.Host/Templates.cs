using System.Text.Json.Nodes;

namespace AutocadMcp.Host;

public static class Templates
{
    public static readonly Tool[] Tools =
    [
        new("cad.run_command_template", "Run a prepared AutoCAD command such as AUDIT or PURGE on a copy of the drawing. Only the listed templates and their typed slots are accepted, never a raw command.",
        [
            new("template_id", Kind.Text, "Template id, for example maintenance.drawing.audit.", true),
            new("slots", Kind.Object, "Values of the template's slots."),
            new("dwg", Kind.Text, "Path of the drawing. It is never written.", true, Also: ["dwg_path"])
        ], Run)
    ];

    static Task<JsonObject> Run(Call call) => throw new NotImplementedException();
}
