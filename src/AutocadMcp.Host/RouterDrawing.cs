using System.Text.Json;
using System.Text.Json.Nodes;
using AutocadMcp.Ir;

namespace AutocadMcp.Host;

public sealed record DrawingJob(string Id, JsonObject Request, Operation Known);

public sealed class RouterDrawing(Services services, RouterArguments asked, Func<IWindow?> attach)
{
    readonly bool windowed = asked.HostMode == "full_autocad";

    public async Task<Executed> Run(CancellationToken stop)
    {
        if (asked.JobPath.Length > 0 || asked.Operation.Length > 0) return await Job(stop);
        if (windowed || asked.WriteMode == "live_edit") return await new WindowScript(services.Home, asked, attach).Run(stop);
        var script = new RouterScript(services, asked);
        if (asked.WriteMode == "write_original") return await script.OnOriginal(stop);
        return asked.Script.Length > 0 ? await script.OnCopy(stop) : await new RouterExtract(services, asked).Run(stop);
    }

    async Task<Executed> Job(CancellationToken stop)
    {
        var answer = new JobAnswer(asked);
        if (asked.Operation.Length > 0 && services.Home.Operations.Find(asked.Operation) is null) return Unknown(asked.Operation);
        JsonObject? request;
        if (asked.JobPath.Length == 0)
            request = new() { ["schema"] = Names.Of("autocad_sdk_job.v1"), ["operation"] = asked.Operation, ["write_mode"] = asked.WriteMode };
        else if (!File.Exists(asked.JobPath)) return answer.Refuse("JOB_NOT_FOUND", -1, $"CAD job file not found: {asked.JobPath}");
        else if ((request = Read(asked.JobPath)) is null) return answer.Refuse("JOB_INVALID", -19, $"CAD job file is not a JSON object with an operation: {asked.JobPath}");

        var id = (string)request["operation"]!;
        if (services.Home.Operations.Find(id) is not { } known) return Unknown(id);
        answer.Operation = id;
        var job = new DrawingJob(id, request, known);
        if (windowed || known.Needs == "window") return await new WindowJob(services.Home, asked, attach).Run(job, stop);
        return await new RouterJob(services, asked).Run(job, stop);

        Executed Unknown(string name)
        {
            answer.Operation = name;
            return answer.Refuse("OPERATION_UNKNOWN", -18, $"Operation '{name}' is not in the operation registry.");
        }
    }

    static JsonObject? Read(string path)
    {
        try { return Json.Parse(File.ReadAllText(path)) is JsonObject job && job["operation"] is JsonValue id && id.TryGetValue(out string? name) && !string.IsNullOrWhiteSpace(name) ? job : null; }
        catch (JsonException) { return null; }
    }
}
