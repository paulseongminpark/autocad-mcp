using System.Text.Json;
using System.Text.Json.Nodes;

namespace AutocadMcp.Ir;

public sealed record PatchStep(int Index, string? Id, string? Name, JsonObject Given, PatchOp? Op, string? Source)
{
    public JsonObject Sent { get; init; } = [];
    public int Position { get; init; } = -1;
    public string Engine => Op!.Target(Given);
}

public sealed class Patch
{
    const string Kind = "cad_patch.v1";
    static readonly string[] Modes = ["write_copy", "write_original", "live_edit"], Conditions = ["preconditions", "postconditions"];

    readonly List<string> errors = [], warnings = [];
    PatchLinks? links;

    Patch(JsonNode? given) => Given = given;

    public JsonNode? Given { get; }
    public JsonObject Body => Given as JsonObject ?? [];
    public IReadOnlyList<string> Errors => errors;
    public IReadOnlyList<string> Warnings => warnings;
    public IReadOnlyList<PatchStep> Steps { get; private set; } = [];
    public IReadOnlyList<PatchCondition> Before { get; private set; } = [];
    public IReadOnlyList<PatchCondition> After { get; private set; } = [];
    public IReadOnlyList<PatchStep> Runnable => [.. Steps.Where(s => s.Op is not null)];
    public IReadOnlyList<PatchStep> Unknown => [.. Steps.Where(s => s.Op is null)];

    public JsonObject Policy => Body["policy"] as JsonObject ?? [];
    public bool StagedCopy => IsTrue(Policy["staged_copy"]);
    public bool Atomic => IsTrue(Policy["atomic"]);
    public bool DryRun => IsTrue(Policy["dry_run"]);
    public bool CarriesOn => !Atomic && Policy["stop_on_error"]?.GetValueKind() is JsonValueKind.False;
    public string WriteMode => Policy["write_mode"] is { } mode ? Text(mode) ?? mode.ToJsonString() : "write_copy";
    public string? StagedPath => Text((Body["target_dwg"] as JsonObject)?["staged_path"]);
    public bool TargetsOriginal => StagedPath is { } staged && Text((Body["target_dwg"] as JsonObject)?["original_path"]) is { } original && SamePath(staged, original);
    public int Operations => (Body["operations"] as JsonArray)?.Count ?? 0;
    public bool DeclaresOutcome => Body["postconditions"] is JsonArray { Count: > 0 };

    public static Patch Read(JsonNode? given)
    {
        var patch = new Patch(given);
        if (given is JsonObject body) patch.Read(body);
        else patch.errors.Add($"patch must be a JSON object, got {(given is null ? "null" : given.GetValueKind().ToString().ToLowerInvariant())}");
        return patch;
    }

    public void RunAfter(int steps) => links?.Shift(steps);

    void Read(JsonObject body)
    {
        if (!Names.Is(Text(body["schema"]), Kind)) errors.Add($"schema must be '{Names.Of(Kind)}' (got {Shown(body["schema"])})");
        foreach (var field in (string[])["schema", "patch_id", "target_dwg", "operations", "policy"])
            if (!body.ContainsKey(field)) errors.Add($"missing required field: {field}");
        if (body.TryGetPropertyValue("patch_id", out var id))
            if (Text(id) is not { } name) errors.Add("patch_id must be a string");
            else if (name.Trim().Length == 0) errors.Add("patch_id must be a non-empty string");
        if (body.TryGetPropertyValue("target_dwg", out var target))
            if (target is not JsonObject) errors.Add("target_dwg must be an object");
            else if (string.IsNullOrWhiteSpace(StagedPath)) errors.Add("target_dwg.staged_path is required (non-empty string)");
            else if (TargetsOriginal) errors.Add("target_dwg.staged_path must differ from original_path");
        if (body.TryGetPropertyValue("operations", out var operations))
            if (operations is not JsonArray list) errors.Add("operations must be an array");
            else if (list.Count == 0) errors.Add("operations[] must contain at least one operation");
            else
            {
                var steps = ReadSteps(list);
                links = new PatchLinks(steps, errors.Add).Tie();
                Steps = steps;
            }
        if (body.TryGetPropertyValue("policy", out var policy))
            if (policy is not JsonObject) errors.Add("policy must be an object");
            else
            {
                if (!StagedCopy) errors.Add("policy.staged_copy must be true (original-DWG safety)");
                if (!Modes.Contains(WriteMode)) errors.Add($"policy.write_mode invalid: {Shown(Policy["write_mode"])}");
            }
        (Before, After) = (ReadConditions(Conditions[0], true), ReadConditions(Conditions[1], false));
    }

    List<PatchStep> ReadSteps(JsonArray operations)
    {
        var steps = new List<PatchStep>();
        var position = 0;
        foreach (var (index, given) in operations.Index())
        {
            var at = $"operations[{index}]";
            if (given is not JsonObject step)
            {
                errors.Add($"{at} must be an object");
                continue;
            }
            var name = Text(step["operation"]);
            var op = name is null ? null : PatchOps.Find(name);
            if (string.IsNullOrWhiteSpace(name)) errors.Add($"{at}.operation is required (non-empty string)");
            else if (op is null) warnings.Add($"{at}.operation '{name}' is not a known operation");
            if (step.TryGetPropertyValue("args", out var args) && args is not JsonObject) errors.Add($"{at}.args must be an object");
            var arguments = args as JsonObject ?? [];
            var sent = op?.Translate(arguments, problem => errors.Add($"{at}.args.{problem}")) ?? [];
            if (HatchPattern.Of(sent) is { } pattern && pattern.Fault is { } fault) errors.Add($"{at}.args.entity.{fault}");
            var source = Text(step["source_handle"]) ?? Text((step["source"] as JsonObject)?["handle"]);
            steps.Add(new(index, Text(step["step_id"]), name, arguments, op, string.IsNullOrWhiteSpace(source) ? null : source.Trim()) { Sent = sent, Position = op is null ? -1 : position++ });
        }
        return steps;
    }

    List<PatchCondition> ReadConditions(string field, bool before)
    {
        if (Body[field] is not { } given) return [];
        if (given is JsonArray list) return [.. list.Select((c, i) => PatchCondition.Read(c, i, before, field, errors.Add)).OfType<PatchCondition>()];
        errors.Add($"{field} must be an array");
        return [];
    }

    static bool SamePath(string a, string b)
    {
        try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
        catch (ArgumentException) { return a == b; }
    }

    static bool IsTrue(JsonNode? value) => value?.GetValueKind() is JsonValueKind.True;

    static string? Text(JsonNode? value) => value?.GetValueKind() is JsonValueKind.String ? value.GetValue<string>() : null;

    static string Shown(JsonNode? value) => value?.ToJsonString(Json.Tight) ?? "null";
}
