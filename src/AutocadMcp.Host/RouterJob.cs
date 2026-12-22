using System.Text.Json.Nodes;
using AutocadMcp.Ir;

namespace AutocadMcp.Host;

public sealed class RouterJob(Services services, RouterArguments asked)
{
    static readonly TimeSpan Limit = TimeSpan.FromMinutes(40);

    readonly Home home = services.Home;

    public async Task<Executed> Run(DrawingJob job, CancellationToken stop)
    {
        var answer = new JobAnswer(asked) { Operation = job.Id };
        if (!File.Exists(asked.InputPath)) return answer.Refuse("INPUT_REQUIRED", -1, "CAD job requires -InputPath <existing.dwg> for Core Console execution.");

        var drawing = Path.GetFullPath(asked.InputPath);
        var folder = Folder(home, asked, "dwg_truth_autocad_cad_job");
        var saves = asked.WriteMode != "read" && job.Known.Modes.Any(m => m != "read");
        var inPlace = saves && asked.WriteMode == "write_original";
        var (request, result) = (Path.Combine(folder, "cad_job_request.json"), Path.Combine(folder, "native_cad_job_result.json"));
        Json.Save(job.Request, request);
        File.Delete(result);
        answer.Kind = inPlace ? "original_input" : saves ? "staged_copy" : "original_readonly";
        answer.Input = saves && !inPlace ? null : drawing;
        answer.Before = answer.After = PatchFolder.Hash(drawing);

        string? backup = null;
        try
        {
            var original = inPlace ? new Original(drawing, folder) : null;
            var saveAs = original?.Beside() ?? (saves ? Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(drawing)}.{Guid.NewGuid().ToString("N")[..8]}.dwg") : null);
            var ran = await services.Engine.Run(new Order(drawing, [new Step(job.Id, job.Request) { Answer = result }], saveAs) { AsDocument = job.Known.Needs == "document", Limit = Limit }, stop);
            if (NativeResult.Finished(result)) NativeResult.Settle(result);
            if (!ran.Ok) return Failed((string?)(ran.Body["steps"]?[0] ?? ran.Body)["error_code"] ?? (string?)ran.Body["error_code"], (string?)(ran.Body["steps"]?[0] ?? ran.Body)["error"] ?? (string?)ran.Body["error"], null);
            if (original is not null)
            {
                backup = original.Backup();
                try { await original.Replace(saveAs!, backup, services.Engine, stop); }
                catch { answer.Saved = false; original.PutAside(saveAs!); throw; }
            }
            answer.Saved = saves;
            answer.Input = saves && !inPlace ? saveAs : drawing;
            answer.After = PatchFolder.Hash(answer.Input!);
            return Told("ok", 0);
        }
        catch (EngineFailure e) { return Failed(e.Code, e.Message, e.Log); }

        Executed Failed(string? code, string? why, string? log)
        {
            if (answer.Input is not null) answer.After = PatchFolder.Hash(answer.Input);
            return Told("native_cad_job_failed", -3, [("error_code", code), ("detail", why), .. log is { Length: > 0 } ? [("stdout_tail", RouterScript.Tail(log))] : ((string, JsonNode?)[])[]]);
        }

        Executed Told(string status, int code, params (string, JsonNode?)[] rest) => answer.Tell(status, code, true,
        [
            ("mode", "native_cad_job"),
            ("engine", Engine()),
            ("job", request),
            ("result_json", File.Exists(result) ? result : null),
            ("result", JobAnswer.Short(result)),
            .. Modules(),
            .. backup is not null && File.Exists(backup) ? [("backup", backup)] : ((string, JsonNode?)[])[],
            .. rest
        ]);
    }

    public static string Folder(Home home, RouterArguments asked, string name) =>
        asked.Out.Length > 0 ? Directory.CreateDirectory(asked.Out).FullName : home.NewRun(name);

    string? Engine()
    {
        try { return home.Autocad.Console; }
        catch (EngineFailure) { return null; }
    }

    (string, JsonNode?)[] Modules()
    {
        string? module = null;
        try { module = Path.Combine(home.Autocad.Unpack(home.Local), home.Autocad.Maker.Engine); }
        catch (EngineFailure) { }
        return [("dbx_module", module), ("crx_module", module)];
    }
}
