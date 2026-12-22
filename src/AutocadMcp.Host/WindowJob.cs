using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using AutocadMcp.Ir;

namespace AutocadMcp.Host;

public sealed class WindowJob(Home home, RouterArguments asked, Func<IWindow?> attach)
{
    static readonly TimeSpan Limit = TimeSpan.FromSeconds(90), Patience = TimeSpan.FromSeconds(30);

    public async Task<Executed> Run(DrawingJob job, CancellationToken stop)
    {
        var answer = new JobAnswer(asked) { Operation = job.Id, Kind = "active_document" };
        try
        {
            using var window = attach();
            if (window is null) return Refuse("NO_ACTIVE_AUTOCAD", -11, "No running AutoCAD COM application was found for full_autocad native job mode.");
            if (window.Drawing is not { } active) return Refuse("NO_ACTIVE_DOCUMENT", -12, "AutoCAD is running but has no active document.");
            if (Other(asked, active) is { } wanted)
                return Refuse("ACTIVE_DOCUMENT_MISMATCH", -13, "Refusing to run a full AutoCAD native job against a different active drawing.", ("requested_input", wanted), ("active_document", active));
            var edits = job.Known.Mode != "read";
            if (edits && asked.WriteMode != "live_edit")
                return Refuse("WRITE_MODE_UNSUPPORTED", -17, "The open drawing is never saved from here. Use -WriteMode live_edit to change it on the screen, or -HostMode coreconsole to save a file.", ("active_document", active));
            if (!await Idle(window, stop)) return Refuse("FULL_AUTOCAD_BUSY_BEFORE_SEND", -15, "AutoCAD is in the middle of a command; nothing was sent.", ("active_document", active));

            var folder = RouterJob.Folder(home, asked, "dwg_truth_autocad_full_job");
            var (request, result) = (Path.Combine(folder, "cad_job_request.json"), Path.Combine(folder, "native_cad_job_result.json"));
            Json.Save(job.Request, request);
            File.Delete(result);
            var engine = new WindowEngine(home, window);
            string? code = null, why = null;
            try
            {
                if (edits)
                {
                    await engine.Edit(request, result, Limit, stop);
                    NativeResult.Settle(result);
                }
                else NativeResult.Write(result, await engine.Read(new Step(job.Id, job.Request), Limit, stop));
                var told = Json.ReadObject(result);
                if ((string?)told["status"] != "ok") (code, why) = ((string?)told["error_code"] ?? "ERROR", (string?)told["error"]);
            }
            catch (EngineFailure e) when (e.Code == "SENDCOMMAND_FAILED") { return Refuse(e.Code, -14, e.Message, ("active_document", active)); }
            catch (EngineFailure e) { (code, why) = (e.Code, e.Message); }

            var written = File.Exists(result);
            (string, JsonNode?)[] rest =
            [
                ("mode", "full_autocad_native_job"), ("host", "full_autocad_com_active_document"), ("active_document", active),
                ("job", request), ("result_json", written ? result : null), ("result", JobAnswer.Short(result))
            ];
            return code is null ? answer.Tell("ok", 0, true, rest) : answer.Tell("native_cad_job_pending_or_failed", 1, true, [.. rest, ("error_code", code), ("detail", why)]);
        }
        catch (COMException e) { return Refuse("FULL_AUTOCAD_UNREACHABLE", -15, e.Message); }

        Executed Refuse(string status, int code, string detail, params (string, JsonNode?)[] rest) =>
            answer.Refuse(status, code, detail, [("limitation_code", "FULL_AUTOCAD_DOCUMENT_IDENTITY_UNBOUND"), .. rest]);
    }

    public static string? Other(RouterArguments asked, string active) =>
        asked.InputPath.Length > 0 && Path.GetFullPath(asked.InputPath) is var wanted && !wanted.Equals(active, StringComparison.OrdinalIgnoreCase) ? wanted : null;

    static async Task<bool> Idle(IWindow window, CancellationToken stop)
    {
        for (var waited = Stopwatch.StartNew(); !window.Idle; await Task.Delay(250, stop))
            if (waited.Elapsed > Patience) return false;
        return true;
    }
}
