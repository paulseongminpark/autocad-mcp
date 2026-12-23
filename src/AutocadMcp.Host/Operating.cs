using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using AutocadMcp.Ir;

namespace AutocadMcp.Host;

public static class Operating
{
    const long Inline = 1 << 20;
    static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);
    static readonly string[] Exports = ["transform.database.dxf_out", "transform.database.save_as", "transform.database.save_as_simple"], Copies = ["transform.database.wblock", "transform.database.wblock_clone"];
    static readonly string[] Targets = ["out", "output_path", "output"];

    public static readonly Tool[] Tools =
    [
        new("cad.run_operation", "Run any implemented operation. Reads open the drawing read-only; writes save a new drawing and never touch the original. cad.registry_list names the operations, cad.registry_explain gives the arguments of one.",
        [
            new("op_id", Kind.Text, "Operation id, for example inspect.layers.", true, Also: ["operation", "id"]),
            new("dwg", Kind.Text, "Path of the drawing.", Also: ["dwg_path"]),
            new("out", Kind.Text, "Folder for the result files.", Also: ["out_dir"]),
            new("write_mode", Kind.Text, "read, write_copy or live_edit. write_original is always refused."),
            new("args", Kind.Object, "Arguments of the operation.")
        ], Run),
        new("cad.live_status", "Whether a running AutoCAD window is attached.", [], Live)
    ];

    static async Task<JsonObject> Run(Call call)
    {
        var id = call.Text("op_id");
        var home = call.Services.Home;
        var folder = Directory.CreateDirectory(call.Maybe("out") ?? home.NewRun("run_op")).FullName;
        var operation = home.Operations.Find(id);
        var given = call.Object("args");
        var mode = call.Maybe("write_mode") is { Length: > 0 } asked ? asked : operation?.Mode;
        var drawing = call.Maybe("dwg");
        var export = Exports.Contains(id) || Copies.Contains(id) ? Targets.Select(t => (string?)given?[t]).FirstOrDefault(p => !string.IsNullOrEmpty(p)) : null;

        JsonObject Report(string status, string? reason) => new()
        {
            ["schema"] = Names.Of("cadctl.run_operation.v1"),
            ["status"] = status,
            ["operation"] = id,
            ["write_mode"] = operation is null ? null : mode,
            ["registry_operation_status"] = operation?.Status,
            ["executed"] = false,
            ["reason"] = reason,
            ["out_dir"] = folder,
            ["result"] = null,
            ["result_ref"] = null,
            ["staged_result"] = null,
            ["original_sha256_before"] = null,
            ["original_sha256_after"] = null,
            ["original_unchanged"] = null
        };

        if (operation is null) return Report("not_found", $"operation '{id}' is not in the operation registry");
        if (operation.Status != "implemented") return Report("blocked", $"operation '{id}' is {operation.Status}: {operation.Reason}");
        if (operation.Tool is { } tool) return Report("blocked", $"'{id}' is the tool {tool}; call that");
        if (operation.Script is { } script) return Report("blocked", $"'{id}' is the script {script}; run that with python");
        if (given?.ContainsKey("operation") == true) return Report("blocked", "INVALID_ARGUMENT: args must not contain 'operation'; op_id names the operation");
        if (mode is "write_original" or "original") return Report("blocked", "write_original is never permitted here; the original drawing is only read");
        if (!operation.Modes.Contains(mode)) return Report("blocked", $"write_mode '{mode}' is not one of {string.Join(", ", operation.Modes)} for '{id}'");
        if (string.IsNullOrEmpty(drawing)) return Report("blocked", "dwg is required");
        if (!File.Exists(drawing)) return Report("blocked", $"input drawing not found: {drawing}");
        if ((Exports.Contains(id) || export is not null) && Refusal(export) is { } refusal) return Report("blocked", refusal);

        var before = Digest.OfFile(drawing);
        var (file, made) = Unused(folder, Path.GetFileNameWithoutExtension(drawing));
        var report = Report("error", null);
        report["original_sha256_before"] = before;
        try
        {
            var answer = await call.Services.Engine.Run(new Order(drawing, [new Step(id, given) { Answer = file }], mode == "read" || export is not null ? null : made) { AsDocument = operation.Needs == "document" }, call.Stop);
            var step = answer.Body["steps"]?[0];
            report["executed"] = step is not null;
            report["status"] = answer.Ok ? "ok" : "error";
            report["error_code"] = Failure(step, answer.Body, "error_code");
            report["reason"] = Failure(step, answer.Body, "error");
            if (answer.Body["saved"] is { } kept)
            {
                report["staged_result"] = (string?)kept["path"];
                report["staged_result_sha256"] = (string?)kept["sha256"];
            }
            if (answer.Body[Answer.Lost] is { } lost) report[Answer.Lost] = lost.DeepClone();
            if (export is not null) report["authorized_native_output_path"] = answer.Ok ? Path.GetFullPath(export) : null;
        }
        catch (EngineFailure e)
        {
            report["error_code"] = e.Code;
            report["reason"] = e.Message;
            if (e.Log is { Length: > 0 }) report["log"] = e.Log;
        }
        var done = (bool)report["executed"]!;
        report["result"] = done && new FileInfo(file).Length <= Inline ? Json.ReadObject(file)["result"]?.DeepClone() : null;
        report["result_ref"] = done ? file : null;
        if (!done) File.Delete(file);
        report["original_sha256_after"] = Digest.OfFile(drawing);
        report["original_unchanged"] = before == (string?)report["original_sha256_after"];
        if ((bool)report["original_unchanged"]! || (string?)report["status"] != "ok") return report;
        report["status"] = "error";
        report["reason"] = "the original drawing changed while the operation ran";
        return report;
    }

    static string? Refusal(string? export) =>
        export is null ? "AUTHORIZED_OUTPUT_PATH_MISSING: give the new file as out, output_path or output"
        : !Path.IsPathFullyQualified(export) ? "AUTHORIZED_OUTPUT_PATH_NOT_ABSOLUTE: give a full path"
        : File.Exists(export) ? "AUTHORIZED_OUTPUT_ALREADY_EXISTS: give a new file"
        : !Directory.Exists(Path.GetDirectoryName(export)) ? "AUTHORIZED_OUTPUT_PARENT_INVALID: the folder does not exist"
        : null;

    static string? Failure(JsonNode? step, JsonObject body, string key) => (string?)(step?[key] ?? body[key]);

    static (string Answer, string Drawing) Unused(string folder, string stem)
    {
        for (var i = 1; ; i++)
        {
            var mark = i == 1 ? "" : $"-{i}";
            var (answer, drawing) = (Path.Combine(folder, $"native_cad_job_result{mark}.json"), Path.Combine(folder, $"{stem}{mark}.dwg"));
            if (File.Exists(answer) || File.Exists(drawing)) continue;
            try { new FileStream(answer, FileMode.CreateNew).Dispose(); }
            catch (IOException) when (File.Exists(answer)) { continue; }
            return (answer, drawing);
        }
    }

    static async Task<JsonObject> Live(Call call)
    {
        var told = new JsonObject { ["schema"] = Names.Of("cadctl.live_status.v1") };
        try
        {
            var seen = await Task.Run(() => { using var window = Window.Attach(); return window is null ? null : Seen(window); }, call.Stop).WaitAsync(Patience, call.Stop);
            (told["status"], told["live"]) = (seen is null ? "not_found" : "ok", seen is not null);
            if (seen is null) told["reason"] = "no AutoCAD window is running";
            else foreach (var (name, value) in seen) told[name] = value?.DeepClone();
        }
        catch (Exception e) when (e is COMException or TimeoutException) { (told["status"], told["live"], told["reason"]) = ("error", true, $"AutoCAD is running but does not answer: {e.Message}"); }
        return told;
    }

    public static JsonObject Seen(IWindow window)
    {
        var idle = window.Idle;
        var seen = new JsonObject { ["autocad_version"] = window.Version, ["idle"] = idle, ["active_document"] = idle ? window.Drawing : null };
        if (!idle) seen["reason"] = "AutoCAD is in the middle of a command and does not tell which drawing is open until it ends";
        return seen;
    }
}
