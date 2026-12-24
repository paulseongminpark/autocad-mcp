using System.Text.Json;
using System.Text.Json.Nodes;
using AutocadMcp.Ir;

namespace AutocadMcp.Host;

public sealed record PatchEnd(string Status, string? Reason);

public sealed class PatchSave(Patch patch, PatchFolder folder, PatchJournal journal, PatchOptions options, JsonObject remarks)
{
    public const string Changed = "the original drawing changed while the patch ran (sha256 before and after differ)";
    readonly IReadOnlyList<PatchStep> steps = patch.Runnable;

    public Maker? By { get; private set; }

    public async Task<(JsonObject? Receipt, PatchEnd? Failure)> Run(IEngine engine, string drawing, string hash, CancellationToken stop)
    {
        WritePatterns();
        var file = folder.NewOutput();
        var order = new Order(drawing, [.. steps.Select(s => new Step(s.Engine, s.Sent))], file) { CarryOn = patch.CarriesOn };
        Answer answer;
        try { answer = await engine.Run(options.Limit is { } limit ? order with { Limit = limit } : order, stop); }
        catch (EngineFailure e) { return Broken(e.Code, e.Message, 0); }
        By = answer.By;
        Answer.Pass(answer.Body, remarks);
        var results = answer.Body["steps"] as JsonArray ?? [];
        var done = results.Count(Passed);
        var failed = steps.Zip(results).Where(p => !Passed(p.Second)).Select(p => Fault(p.First, p.Second!)).ToArray();
        if (failed.Length > 0 && (done == 0 || !patch.CarriesOn)) return Stopped(failed[0], done);
        if (failed.Length == 0 && !answer.Ok || results.Count < steps.Count || !File.Exists(file)) return Broken((string?)answer.Body["error_code"], (string?)answer.Body["error"] ?? "it saved no drawing", done);
        if (Now(drawing) != hash)
        {
            File.Delete(file);
            return Failed("blocked", Changed, done);
        }
        var receipt = new JsonObject
        {
            ["patch_sha256"] = Digest.Of(patch.Given), ["original_sha256"] = hash, ["output_sha256"] = Digest.OfFile(file), ["saved_as"] = file,
            ["operations"] = new JsonArray([.. steps.Zip(results).Where(p => Passed(p.Second)).Select(p => Applied(p.First, p.Second!))]), ["failed"] = new JsonArray([.. failed])
        };
        Answer.Pass(answer.Body, receipt);
        return (receipt, null);
    }

    public static string? Now(string drawing)
    {
        try { return Digest.OfFile(drawing); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    static JsonObject Fault(PatchStep step, JsonNode result) => new()
    {
        ["index"] = step.Index, ["step_id"] = step.Id, ["operation"] = step.Name, ["native_op"] = step.Engine, ["error_code"] = (string?)result["error_code"], ["reason"] = (string?)result["error"]
    };

    (JsonObject?, PatchEnd?) Stopped(JsonObject failed, int done)
    {
        journal["failed_op"] = failed;
        return Failed(options.Batch && done == 0 ? "blocked" : "partial", $"operation [{failed["index"]}] {failed["operation"]} ({failed["native_op"]}) failed, nothing was saved: {failed["error_code"]}: {failed["reason"]}", done);
    }

    (JsonObject?, PatchEnd?) Broken(string? code, string? reason, int done)
    {
        journal["error_code"] = code;
        return Failed("error", $"the engine could not apply the patch, nothing was saved: {code}: {reason}", done);
    }

    (JsonObject?, PatchEnd?) Failed(string status, string reason, int done)
    {
        journal.Step("apply", "fail", ("reason", reason));
        journal["op_count_applied"] = 0;
        journal["batch"] = Batch(status, steps.Count, done);
        return (null, new(status, reason));
    }

    public static JsonObject Batch(string status, int total, int done) =>
        new() { ["schema"] = Names.Of("cad_patch.batch_execution.v1"), ["status"] = status, ["ops_total"] = total, ["ops_ok"] = done };

    public static JsonObject HandleMap(Patch patch, JsonArray operations)
    {
        var handles = operations.OfType<JsonObject>().Where(o => o["handle"] is not null).ToDictionary(o => (int)o["index"]!, o => (string)o["handle"]!);
        var sources = patch.Runnable.Where(s => s.Source is not null).ToArray();
        var pairs = new JsonObject();
        foreach (var step in sources)
            if (handles.TryGetValue(step.Index, out var made)) pairs[step.Source!] = made;
        return new()
        {
            ["schema"] = Names.Of("handle_map.v1"), ["pairs"] = pairs,
            ["coverage"] = new JsonObject { ["ops_with_source"] = sources.Length, ["ops_with_new_handle"] = handles.Count, ["mapped"] = sources.Count(s => handles.ContainsKey(s.Index)) }
        };
    }

    void WritePatterns()
    {
        foreach (var step in steps)
            if (HatchPattern.Of(step.Sent) is { } pattern)
            {
                var file = Path.Combine(folder.Patterns, pattern.File);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, pattern.Text);
                pattern.Entity["pattern_pat_path"] = file.Replace('\\', '/');
            }
    }

    static JsonObject Applied(PatchStep step, JsonNode answer)
    {
        var applied = new JsonObject { ["index"] = step.Index, ["native_op"] = step.Engine };
        if (step.Op!.Made is { } made && At(answer["result"], made) is { } handle) applied["handle"] = handle;
        if (answer[Answer.Warnings] is { } warnings) applied[Answer.Warnings] = warnings.DeepClone();
        return applied;
    }

    static string? At(JsonNode? node, string path)
    {
        foreach (var name in path.Split('.'))
            node = node switch { JsonArray list when int.TryParse(name, out var i) && i < list.Count => list[i], JsonObject body => body[name], _ => null };
        return node?.GetValueKind() is JsonValueKind.String ? node.GetValue<string>() : null;
    }

    static bool Passed(JsonNode? result) => (string?)result?["status"] == "ok";
}
