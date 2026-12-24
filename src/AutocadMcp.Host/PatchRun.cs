using System.Text.Json;
using System.Text.Json.Nodes;
using AutocadMcp.Ir;

namespace AutocadMcp.Host;

public sealed class PatchRun
{
    const int Shown = 10;
    readonly Services services;
    readonly PatchParts parts;
    readonly PatchOptions options;
    readonly PatchFolder folder;
    readonly PatchJournal journal;
    readonly Patch patch;
    readonly string drawing;
    readonly CancellationToken stop;
    readonly JsonObject conditions = [], remarks = [];
    PatchFacts? before, after;
    string? hash;
    Maker? by;

    PatchRun(Services services, PatchParts parts, PatchOptions options, PatchFolder folder, PatchJournal journal, Patch patch, string drawing, CancellationToken stop) =>
        (this.services, this.parts, this.options, this.folder, this.journal, this.patch, this.drawing, this.stop) = (services, parts, options, folder, journal, patch, drawing, stop);

    public static async Task<JsonObject> Apply(Services services, PatchParts parts, PatchOptions options, JsonNode? given, string drawing, string into, CancellationToken stop)
    {
        var folder = new PatchFolder(Path.GetFullPath(into));
        var id = (given as JsonObject)?["patch_id"];
        drawing = Path.GetFullPath(drawing);
        using var hold = folder.Hold();
        if (hold is null) return Refused("another run is working in it");
        var (finished, refusal) = folder.Look(given, drawing, options.Resume);
        if (refusal is not null) return Refused(refusal);
        if (given is not null) Json.Save(given, folder.Patch);
        var run = new PatchRun(services, parts, options, folder, new(folder, id, finished), Patch.Read(given), drawing, stop);
        return run.Finish(await run.Run());

        JsonObject Refused(string why) => new()
        {
            ["schema"] = Names.Of("cad_patch.result.v1"), ["status"] = "blocked", ["patch_id"] = id?.DeepClone(), ["out_dir"] = folder.Root, ["original_unchanged"] = null, ["journal"] = null,
            ["artifacts"] = new JsonArray(), ["reason"] = $"cannot use this out_dir, nothing was changed: {why}; choose a new out_dir"
        };
    }

    async Task<PatchEnd> Run()
    {
        journal.Keep("patch", folder.Patch);
        if (Unfit() is { } unfit) return unfit;
        if (!File.Exists(drawing)) return new("blocked", $"input DWG not found: {drawing}");
        try { hash = Digest.OfFile(drawing); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new("blocked", $"input DWG cannot be read: {e.Message}"); }
        journal["inspects"] = new JsonObject { ["pre"] = options.ReadBefore ? "full" : "skip", ["post"] = options.ReadAfter ? "full" : "skip" };

        var saves = journal.Applied is null;
        var together = saves && options.ReadBefore && patch.Before.Count == 0;
        if (!together && (await Read("pre", drawing, options.ReadBefore) ?? Admit()) is { } refused) return refused;
        if (saves)
        {
            var save = new PatchSave(patch, folder, journal, options);
            var (receipt, failure) = await save.Run(services.Engine, drawing, hash, together ? [Graph("pre")] : [], stop);
            by = save.By;
            if ((failure ?? (together ? Admit() : null)) is { } stopped) return stopped;
            journal.Step("apply", "pass", ("op_count", patch.Runnable.Count), ("staged_output", folder.Output));
            journal.Commit(receipt!);
            File.Move((string)receipt!["saved_as"]!, folder.Output);
        }
        else journal["already_applied"] = true;
        Report(journal.Applied!);
        return await Read("post", folder.Output, options.ReadAfter) ?? Judged();
    }

    PatchEnd? Unfit()
    {
        journal.Step("validate_patch_schema", patch.Errors.Count == 0 ? "pass" : "fail", ("errors", Texts(patch.Errors)), ("warnings", Texts(patch.Warnings)));
        if (patch.Errors.Count > 0) return new("blocked", $"schema validation failed: {string.Join("; ", patch.Errors)}");
        var plan = new PatchPlan(patch);
        journal.Step("classify_patch_risk", plan.Risk is Risk.Blocked ? "blocked" : "pass", ("risk", plan.Risk.ToString().ToLowerInvariant()), ("reasons", plan.RiskReasons));
        if (plan.Risk is Risk.Blocked) return new("blocked", $"risk classified blocked: {plan.RiskReasons}");
        journal.Step("guards", plan.GuardsOk ? "pass" : "fail", ("guards", plan.Guards));
        if (!plan.GuardsOk) return new("blocked", $"guards failed: {plan.FailedGuards}");
        var unknown = patch.Unknown;
        if (unknown.Count > 0)
            journal["deferred_ops"] = new JsonArray([.. unknown.Select(u => new JsonObject { ["index"] = u.Index, ["operation"] = u.Name, ["status"] = "deferred", ["reason"] = $"unknown patch operation '{u.Name}'" })]);
        var nothing = patch.Runnable.Count == 0 || patch.Atomic && unknown.Count > 0;
        journal.Step("resolve_native_write_ops", nothing ? "not_implemented" : "pass", ("op_count", patch.Runnable.Count), ("deferred", unknown.Count));
        return nothing ? new("not_implemented", $"unknown patch operation {string.Join(", ", unknown.Select(u => $"'{u.Name}'").Distinct())}, nothing was applied (known: {string.Join(", ", PatchOps.All.Select(o => o.Name).Order())})") : null;
    }

    Step Graph(string when)
    {
        var file = folder.Graph(when);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        return new("inspect.database.graph", new JsonObject { ["xrefs"] = false }) { Answer = file };
    }

    async Task<PatchEnd?> Read(string when, string file, bool wanted)
    {
        if (!wanted) return null;
        try
        {
            var answer = await services.Engine.Run(new(file, [Graph(when)]), stop);
            by = answer.By;
            answer.Tell(remarks);
            if (answer.Ok) return null;
            var fault = (answer.Body?["steps"] as JsonArray)?.FirstOrDefault() ?? answer.Body;
            return Unread(when, $"{(string?)fault?["error_code"]}: {(string?)fault?["error"]}");
        }
        catch (EngineFailure e) { return Unread(when, $"{e.Code}: {e.Message}"); }
    }

    PatchEnd Unread(string when, string why)
    {
        journal.Step($"{when}_inspect", "fail", ("reason", why));
        return new(when == "pre" ? "error" : "partial", $"{when}-inspect failed: {why}");
    }

    PatchEnd? Measure(string when, string file, bool wanted, IEnumerable<PatchCondition> asked, ref PatchFacts? facts)
    {
        if (wanted)
            try
            {
                var sha = when == "pre" ? hash! : (string)journal.Applied!["output_sha256"]!;
                parts.Build(folder.Graph(when), new(file, new FileInfo(file).Length, sha, Reading.Now(), Reading.Producer(by)) { Original = drawing, Phase = when }, folder.Ir(when));
                File.Delete(folder.Graph(when));
                facts = PatchFacts.Read(folder.Ir(when), asked);
                journal.Keep("ir", folder.Ir(when));
                journal[$"{when}_ir"] = folder.Ir(when);
            }
            catch (Exception e) when (IsData(e)) { return Unread(when, e.Message); }
        journal.Step($"{when}_inspect", wanted ? "pass" : "skipped_by_option", ("entity_count", facts?.Entities));
        journal[when == "pre" ? "entity_count_before" : "entity_count_after"] = facts?.Entities;
        return null;
    }

    PatchEnd? Admit()
    {
        if (Measure("pre", drawing, options.ReadBefore, [.. patch.Before, .. patch.After], ref before) is { } unread) return unread;
        var held = Judge("preconditions", patch.Before, before);
        var refusal = PatchCondition.Describe(held, "fail") is { } failed ? $"preconditions failed, nothing was applied: {failed}"
            : before is not null && PatchCondition.Describe(held.Concat(Records(patch.After, before)), "not_evaluated") is { } unknown ? $"conditions cannot be evaluated on this drawing, nothing was applied: {unknown}" : null;
        journal.Step("preconditions", refusal is null ? before is null && held.Count > 0 ? "skipped_by_option" : "pass" : "blocked", ("reason", refusal));
        return refusal is null ? null : new("blocked", refusal);
    }

    void Report(JsonObject receipt)
    {
        var (operations, failed) = ((JsonArray)receipt["operations"]!, Lost(receipt));
        journal.Keep("dwg_staged", folder.Output);
        journal["staged_output"] = folder.Output;
        journal["batch"] = PatchSave.Batch(failed.Count == 0 ? "ok" : "partial", operations.Count + failed.Count, operations.Count);
        journal["op_count_applied"] = operations.Count;
        if (!options.Batch) journal["applied_ops"] = operations;
        if (failed.Count > 0) journal["failed_ops"] = failed;
        Answer.Pass(receipt, remarks);
        Json.Save(PatchSave.HandleMap(patch, operations), folder.HandleMap);
    }

    PatchEnd Judged()
    {
        if (Measure("post", folder.Output, options.ReadAfter, patch.After, ref after) is { } unread) return unread;
        var outcome = Judge("postconditions", patch.After, after);
        journal.Postconditions = outcome.DeepClone();
        var problem = PatchCondition.Describe(outcome, "fail") is { } failed ? $"postconditions failed: {failed}"
            : after is not null && PatchCondition.Describe(outcome, "not_evaluated") is { } unknown ? $"postconditions could not be evaluated: {unknown}" : null;
        journal.Step("postconditions", problem is not null ? "fail" : after is null && outcome.Count > 0 ? "skipped_by_option" : "pass", ("reason", problem));
        if (before is not null && after is not null && Prove() is { } unproven) return unproven;
        var left = Named("are unknown and were not applied", [.. patch.Unknown.Select(u => $"[{u.Index}] {u.Name}")]);
        var lost = Named("failed and were left out", [.. Lost(journal.Applied!).Select(f => $"[{f!["index"]}] {f["operation"]}: {f["error_code"]}: {f["reason"]}")]);
        return new[] { problem, left, lost }.OfType<string>().ToArray() is { Length: > 0 } reasons ? new("partial", string.Join("; ", reasons)) : new("ok", null);
    }

    static JsonArray Lost(JsonObject receipt) => receipt["failed"] as JsonArray ?? [];

    static string? Named(string what, string[] operations) =>
        operations.Length == 0 ? null : $"{operations.Length} operation(s) {what}: {string.Join(", ", operations.Take(Shown))}{(operations.Length > Shown ? $" and {operations.Length - Shown} more" : "")}";

    PatchEnd? Prove()
    {
        var step = "compute_diff";
        try
        {
            journal["diff_summary"] = parts.Compare(folder.Ir("pre"), folder.Ir("post"), folder.Diff);
            journal["diff"] = folder.Diff;
            journal.Keep("diff", folder.Diff);
            journal.Step(step, "pass", ("diff_path", folder.Diff));
            step = "validate";
            journal.Original = Original();
            journal.Save(null);
            var report = parts.Check(services.Home, folder.Root, folder.Ir("post"), folder.Diff, folder.Patch);
            Json.Save(report, folder.Report);
            journal["validation_status"] = report["status"];
            journal.Keep("validation_report", folder.Report);
            journal.Step(step, "pass", ("report", folder.Report), ("validation_status", report["status"]?.DeepClone()));
            return null;
        }
        catch (Exception e) when (IsData(e))
        {
            journal.Step(step, "fail", ("reason", e.Message));
            return new("partial", $"{step} failed: {e.Message}");
        }
    }

    JsonObject Finish(PatchEnd end)
    {
        foreach (var (name, value) in remarks) journal[name] = value;
        if (hash is not null) journal.Original ??= Original();
        if (journal.Original is not { } original) return journal.Finish(end);
        var unchanged = (bool)original["unchanged"]!;
        journal.Step("original_unchanged_proof", unchanged ? "pass" : "fail");
        return journal.Finish(unchanged ? end : new("blocked", "the original drawing changed while the patch ran (sha256 before and after differ)"));
    }

    JsonObject Original()
    {
        string? now;
        try { now = Digest.OfFile(drawing); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { now = null; }
        return new() { ["original_path"] = drawing, ["sha256_before"] = hash, ["sha256_after"] = now, ["unchanged"] = now == hash };
    }

    JsonArray Judge(string field, IReadOnlyList<PatchCondition> asked, PatchFacts? now)
    {
        var records = Records(asked, now);
        conditions[field] = records;
        journal["conditions"] = conditions;
        return records;
    }

    JsonArray Records(IReadOnlyList<PatchCondition> asked, PatchFacts? now) => new([.. asked.Select(c => c.Judge(before?.Facts, now?.Facts))]);

    static bool IsData(Exception e) => e is JsonException or IOException or InvalidDataException or InvalidOperationException or FormatException;

    static JsonArray Texts(IEnumerable<string> texts) => [.. texts.Select(t => (JsonNode)t)];
}
