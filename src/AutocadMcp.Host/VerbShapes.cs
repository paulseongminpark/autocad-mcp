using System.Text.Json;
using System.Text.Json.Nodes;
using AutocadMcp.Ir;

namespace AutocadMcp.Host;

public static class VerbShapes
{
    const string Unread = "IR load: ";

    public static JsonObject? Validate(JsonObject given)
    {
        if (Text(given, "ir") is not { } ir) return null;
        if (!File.Exists(ir)) return Stated("cadctl.validate.v1", "blocked", $"IR file not found: {ir}");
        if (Text(given, "run_dir") is null) given["run_dir"] = Path.GetDirectoryName(Path.GetFullPath(ir));
        return null;
    }

    public static JsonObject Report(JsonObject report)
    {
        var unread = report["errors"]?.AsArray().Select(e => (string?)e).FirstOrDefault(e => e?.StartsWith(Unread, StringComparison.Ordinal) == true);
        var answer = Stated("cadctl.validate.v1", unread is null ? "ok" : "error", unread);
        answer["report"] = report;
        return answer;
    }

    public static JsonObject? DryRun(JsonObject given)
    {
        given["patch"] ??= new JsonObject();
        return null;
    }

    public static JsonObject? Diff(JsonObject given) =>
        Text(given, "pre_ir") is not null && Text(given, "post_ir") is not null
            ? null
            : Stated("cad_diff.v1", "blocked", "diff requires --before/--after or --pre-ir/--post-ir");

    public static JsonObject? Membership(JsonObject given)
    {
        var scope = Text(given, "geometry_scope");
        var reason =
            given["target_layers"] is not JsonArray layers || layers.Count == 0
                || !layers.All(l => l?.GetValueKind() is JsonValueKind.String && ((string)l!).Length > 0)
                || layers.Select(l => (string)l!).Distinct().Count() != layers.Count ? "target_layers must be non-empty and unique"
            : scope is not (null or "strict_layer_entities_v1" or "linear_segments_v1") ? "geometry_scope must be strict_layer_entities_v1 or linear_segments_v1"
            : null;
        if (reason is null) return null;
        var answer = Refused("cadctl.display_membership.v1", "BLOCKED", reason);
        answer["operation"] = "e2.inspect.xclip_membership";
        answer["execution_context"] = "dedicated_full_autocad";
        answer["geometry_scope"] = scope ?? "strict_layer_entities_v1";
        answer["out_dir"] = given["out"]?.DeepClone();
        return answer;
    }

    public static JsonObject? Template(JsonObject given)
    {
        if (Text(given, "dwg") is not null || Text(given, "dwg_path") is not null) return null;
        var answer = Refused("cadctl.run_command_template.v1", "blocked", "run_command_template requires a dwg path (a copy is staged)");
        answer["template_id"] = given["template_id"]?.DeepClone();
        answer["staged_copy"] = null;
        answer["original_unchanged"] = null;
        return answer;
    }

    static string? Text(JsonObject given, string name) =>
        given[name] is JsonValue value && value.TryGetValue(out string? text) && text.Length > 0 ? text : null;

    static JsonObject Stated(string schema, string status, string? reason)
    {
        var answer = new JsonObject { ["schema"] = Names.Of(schema), ["status"] = status };
        if (reason is not null) answer["reason"] = reason;
        return answer;
    }

    static JsonObject Refused(string schema, string status, string reason)
    {
        var answer = Stated(schema, status, reason);
        answer["executed"] = false;
        return answer;
    }
}
