using System.Text.Json.Nodes;

namespace AutocadMcp.Ir;

public sealed class PatchPlan
{
    readonly Patch patch;
    readonly List<string> reasons = [];
    readonly (string Name, bool Ok, string Message)[] guards;

    public PatchPlan(Patch patch)
    {
        this.patch = patch;
        Risk = Grade();
        guards = [Guard("require_staged_copy", NeedsStagedCopy()), Guard("reject_write_original_by_default", RefusesOriginal()), Guard("require_validation", NeedsOutcome())];
    }

    public Risk Risk { get; }
    public string RiskReasons => string.Join("; ", reasons);
    public string FailedGuards => string.Join(", ", guards.Where(g => !g.Ok).Select(g => g.Name));
    public bool GuardsOk => guards.All(g => g.Ok);

    public JsonArray Guards => new([.. guards.Select(g => new JsonObject { ["ok"] = g.Ok, ["guard"] = g.Name, ["message"] = g.Message })]);

    public JsonObject Report() => new()
    {
        ["schema"] = Names.Of("cad_patch.dry_run.v1"),
        ["patch_id"] = patch.Body["patch_id"]?.DeepClone(),
        ["schema_validation"] = new JsonObject { ["valid"] = patch.Errors.Count == 0, ["errors"] = Texts(patch.Errors), ["warnings"] = Texts(patch.Warnings) },
        ["risk"] = new JsonObject
        {
            ["risk"] = Shown(Risk),
            ["reasons"] = Texts(reasons),
            ["per_op"] = new JsonArray([.. (Risk is Risk.Blocked ? [] : patch.Steps).Select(s => new JsonObject { ["index"] = s.Index, ["operation"] = s.Name, ["risk"] = Shown(Of(s)) })])
        },
        ["guards"] = Guards,
        ["guards_ok"] = GuardsOk,
        ["planned_ops"] = new JsonArray([.. patch.Steps.Select(Planned)]),
        ["status"] = patch.Errors.Count == 0 && GuardsOk ? "planned" : "rejected",
        ["notes"] = Texts(Notes())
    };

    static JsonObject Planned(PatchStep step)
    {
        var planned = new JsonObject
        {
            ["index"] = step.Index, ["step_id"] = step.Id, ["operation"] = step.Name, ["registry_op"] = step.Op is null ? null : step.Engine,
            ["registry_status"] = step.Op is null ? null : "implemented", ["args"] = step.Given.DeepClone(), ["risk"] = Shown(Of(step))
        };
        if (step.Op is not null && !JsonNode.DeepEquals(step.Given, step.Sent)) planned["engine_args"] = step.Sent.DeepClone();
        return planned;
    }

    static (string, bool, string) Guard(string name, (bool Ok, string Message) verdict) => (name, verdict.Ok, verdict.Message);

    IEnumerable<string> Notes()
    {
        if (patch.Errors.Count > 0) yield return $"schema validation failed: {string.Join("; ", patch.Errors)}";
        if (!GuardsOk) yield return $"guards failed: {FailedGuards}";
        if (patch.DryRun) yield return "policy.dry_run is true: planned only, nothing is applied";
    }

    Risk Grade()
    {
        if (patch.Given is not JsonObject) return Blocked("patch is not an object");
        if (!patch.StagedCopy) return Blocked("policy.staged_copy is not true");
        if (WritesOriginal) return Blocked($"policy.write_mode={patch.WriteMode} targets the original/active doc");
        if (patch.Operations == 0) reasons.Add("patch has no operations");
        var unproven = patch.Steps.Any(s => s.Op?.Risk > Risk.Low) && !patch.DeclaresOutcome;
        if (unproven) reasons.Add("mutates/deletes existing entities with no postconditions to verify the result");
        return unproven ? Risk.High : patch.Steps.Select(Of).DefaultIfEmpty(Risk.Low).Max();
    }

    Risk Blocked(string reason)
    {
        reasons.Add(reason);
        return Risk.Blocked;
    }

    bool WritesOriginal => patch.WriteMode is "write_original" or "live_edit";

    (bool, string) NeedsStagedCopy() =>
        patch.Given is not JsonObject ? (false, "patch is not an object")
        : !patch.StagedCopy ? (false, "policy.staged_copy must be true")
        : string.IsNullOrWhiteSpace(patch.StagedPath) ? (false, "target_dwg.staged_path missing")
        : patch.TargetsOriginal ? (false, "staged_path equals original_path (would touch original)")
        : (true, "staged copy is distinct from original");

    (bool, string) RefusesOriginal() =>
        patch.Given is not JsonObject ? (false, "patch is not an object")
        : WritesOriginal ? (false, $"write_mode={patch.WriteMode} refused by default (no original/active writes)")
        : (true, $"write_mode={patch.WriteMode} is safe");

    (bool, string) NeedsOutcome() =>
        patch.Given is not JsonObject ? (false, "patch is not an object")
        : patch.Operations > 0 && !patch.DeclaresOutcome ? (false, "patch mutates but declares no postconditions to validate")
        : (true, "validation conditions present (or no-op)");

    static Risk Of(PatchStep step) => step.Op?.Risk ?? Risk.High;

    static string Shown(Risk risk) => risk switch { Risk.Low => "low", Risk.Medium => "medium", Risk.High => "high", _ => "blocked" };

    static JsonArray Texts(IEnumerable<string> texts) => [.. texts.Select(t => (JsonNode)t)];
}
