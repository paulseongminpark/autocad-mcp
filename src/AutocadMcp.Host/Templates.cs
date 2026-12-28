using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using AutocadMcp.Ir;

namespace AutocadMcp.Host;

public static class Templates
{
    public static readonly Tool[] Tools =
    [
        new("cad.run_command_template", "Run a prepared AutoCAD command such as AUDIT or PURGE on a copy of the drawing. Only prepared templates and their typed slots are accepted, never a raw command. A template_id that does not exist, such as list, is answered with every template and its slots.",
        [
            new("template_id", Kind.Text, "Template id, for example maintenance.drawing.audit.", true),
            new("slots", Kind.Object, "Values of the template's slots."),
            new("dwg", Kind.Text, "Path of the drawing. It is never written.", true, Also: ["dwg_path"])
        ], Run)
    ];

    static string Takes(TemplateSlot slot) => slot.Type switch
    {
        SlotType.Choice => string.Join(" or ", slot.Values),
        SlotType.Whole or SlotType.Number => $"{slot.Type} from {slot.Min} to {slot.Max}".ToLowerInvariant(),
        _ => slot.Type.ToString().ToLowerInvariant()
    } + (slot.Default is { } usual ? $"; {usual.ToJsonString()} when left out" : "");

    static async Task<JsonObject> Run(Call call)
    {
        var id = call.Text("template_id");
        var drawing = call.Text("dwg");
        var slots = call.Object("slots") ?? [];
        var home = call.Services.Home;
        var report = new JsonObject
        {
            ["schema"] = Names.Of("cadctl.run_command_template.v1"),
            ["template_id"] = id,
            ["executed"] = false,
            ["staged_copy"] = null,
            ["original_unchanged"] = null
        };

        Template? template;
        try
        {
            var all = Load(Path.Combine(home.Config, "command_templates"));
            if (!all.TryGetValue(id, out template))
            {
                report["status"] = "not_found";
                report["reason"] = $"template '{id}' is not one of {string.Join(", ", all.Keys.Order(StringComparer.Ordinal))}";
                report["templates"] = new JsonObject(all.OrderBy(t => t.Key, StringComparer.Ordinal).Select(t => KeyValuePair.Create(t.Key, (JsonNode?)new JsonObject(t.Value.Slots.Values.Where(s => s.Type != SlotType.Copy).Select(s => KeyValuePair.Create(s.Name, (JsonNode?)Takes(s)))))));
                return report;
            }
        }
        catch (Exception e) when (e is TemplateRefusal or JsonException or IOException or InvalidOperationException or ArgumentException)
        {
            report["status"] = "error";
            report["reason"] = $"the command templates could not be loaded: {e.Message}";
            report["error"] = Error("INVALID_TEMPLATE_REGISTRY", e.Message);
            return report;
        }

        var inner = new JsonObject { ["schema"] = Names.Of("autocad_sdk_result.v2"), ["operation"] = id, ["write_mode"] = template.WriteMode };
        report["write_mode"] = template.WriteMode;

        JsonObject Finish(string status)
        {
            report["status"] = status;
            inner["status"] = status;
            report["result"] = inner;
            return report;
        }

        JsonObject Fail(string status, string code, string message, bool retryable = false, JsonObject? details = null)
        {
            report["reason"] = message;
            report["error"] = Error(code, message, retryable, details);
            inner["error"] = report["error"]!.DeepClone();
            return Finish(status);
        }

        if (!template.HeadlessSafe) return Fail("blocked", "ATTENDED_ONLY_TEMPLATE", $"template '{id}' is not certified to run without a person at AutoCAD (headless_safe=false)");
        if (!File.Exists(drawing)) return Fail("blocked", "PRECONDITION_FAILED", $"input DWG not found: {drawing}");

        string? folder = null;
        string Folder() => folder ??= home.NewRun("command_template_" + id.Replace('.', '_'));
        string Copy() => Path.Combine(Folder(), Path.GetFileNameWithoutExtension(drawing) + ".dwg");

        IReadOnlyList<string> tokens;
        JsonObject args;
        try { (tokens, args) = template.Render(slots, Copy); }
        catch (TemplateRefusal e) { return Fail("blocked", e.Code, e.Message, details: e.Details); }

        var before = Digest.OfFile(drawing);
        var copy = Copy();
        if (FileCopy.ThatOpens(drawing, copy) is { } mended) report[Answer.Warnings] = new JsonArray(mended);
        var mark = "AMCP" + Guid.NewGuid().ToString("N")[..8];
        var script = new Script(copy, TemplateConsole.Script(tokens, mark)) { Writes = true };
        var scriptFile = Path.Combine(Folder(), id.Replace('.', '_') + ".scr");
        await File.WriteAllLinesAsync(scriptFile, script.Lines, call.Stop);

        Played played;
        try { played = await call.Services.Engine.Play(script, call.Stop); }
        catch (EngineFailure e) when (e.Code is "AUTOCAD_NOT_FOUND" or Engines.NoneFits) { return Fail("unavailable", "HOST_UNAVAILABLE", e.Message, true); }
        catch (EngineFailure e) { return Fail("error", e.Code, e.Message); }
        catch (Win32Exception e) { return Fail("unavailable", "HOST_UNAVAILABLE", $"accoreconsole did not start: {e.Message}", true); }

        var log = Path.Combine(Folder(), "console.log");
        await File.WriteAllTextAsync(log, played.Output, call.Stop);
        var after = Digest.OfFile(drawing);
        var verdict = TemplateConsole.Judge(template, played.Output, mark);

        report["executed"] = true;
        report["staged_copy"] = copy;
        report["original_unchanged"] = before == after;
        report["stdout"] = log;
        inner["diagnostics"] = new JsonObject { ["exit_code"] = played.ExitCode, ["stdout_ref"] = log };
        inner["result"] = new JsonObject
        {
            ["template_id"] = id,
            ["args"] = args,
            ["postconditions"] = verdict.Postconditions,
            ["stdout_tail"] = string.Join('\n', played.Output.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => !string.IsNullOrWhiteSpace(l)).TakeLast(20))
        };
        inner["details"] = new JsonObject
        {
            ["original_input"] = Path.GetFullPath(drawing),
            ["original_sha256_before"] = before,
            ["original_sha256_after"] = after,
            ["staged_input"] = copy,
            ["scr_path"] = scriptFile
        };

        return before != after ? Fail("error", "ORIGINAL_MUTATED", "the original drawing changed while the template ran")
            : played.TimedOut ? Fail("error", "ACCORECONSOLE_TIMEOUT", $"accoreconsole did not exit within {script.Limit.TotalSeconds:0} s", true)
            : played.ExitCode != 0 && !verdict.Waiting ? Fail("partial", "ROUTE_NONZERO_EXIT", $"accoreconsole exited {played.ExitCode}")
            : verdict.Code is { } code ? Fail("partial", code, verdict.Message!)
            : Finish("ok");
    }

    static Dictionary<string, Template> Load(string folder) => Directory.GetFiles(folder, "*.json").Select(file =>
    {
        var template = Template.Read(Json.ReadObject(file));
        return template.Id == Path.GetFileNameWithoutExtension(file) ? template : throw TemplateRefusal.Registry($"{Path.GetFileName(file)} declares the template '{template.Id}'");
    }).ToDictionary(t => t.Id, StringComparer.Ordinal);

    static JsonObject Error(string code, string message, bool retryable = false, JsonObject? details = null) =>
        new() { ["code"] = code, ["message"] = message, ["retryable"] = retryable, ["details"] = details?.DeepClone() ?? new JsonObject() };
}
