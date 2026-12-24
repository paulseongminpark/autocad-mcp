using System.Text.Json.Nodes;
using AutocadMcp.Ir;

namespace AutocadMcp.Host;

sealed class MembershipRun(IEngine engine, string folder, string drawing, string[] layers, string scope, TimeSpan limit)
{
    public const string Strict = "strict_layer_entities_v1", Linear = "linear_segments_v1";
    const string Operation = "e2.inspect.xclip_membership", Context = "autocad_console";

    readonly string raw = Path.Combine(folder, "native_cad_job_result.json");

    public string Receipt { get; } = Path.Combine(folder, "display_membership_receipt.json");

    public JsonObject Told(string status, string reason) => new()
    {
        ["schema"] = Names.Of("cadctl.display_membership.v1"),
        ["status"] = status,
        ["reason"] = reason,
        ["executed"] = false,
        ["execution_context"] = Context,
        ["operation"] = Operation,
        ["out_dir"] = folder,
        ["geometry_scope"] = scope
    };

    public async Task<JsonObject> Observe(CancellationToken stop)
    {
        if (Problem() is { } problem) return Told("BLOCKED", problem);
        Evidence source;
        try { source = Seen(Path.GetFullPath(drawing)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Told("BLOCKED", $"input DWG cannot be read: {e.Message}"); }

        var told = await Ask(source, stop);
        var after = Seen(source.Path).Sha256;
        told["original_sha256_before"] = source.Sha256;
        told["original_sha256_after"] = after;
        told["original_unchanged"] = after == source.Sha256;
        if (after == source.Sha256) return told;
        told["status"] = "BLOCKED";
        told["reason"] = "the source DWG changed while it was being inspected";
        return told;
    }

    string? Problem() =>
        scope is not (Strict or Linear) ? $"geometry_scope must be {Strict} or {Linear}"
        : layers.Any(string.IsNullOrWhiteSpace) ? "every target layer must be a non-empty string"
        : layers.Length == 0 || layers.Distinct().Count() != layers.Length ? "target_layers must be non-empty and unique"
        : !File.Exists(drawing) || !Path.GetExtension(drawing).Equals(".dwg", StringComparison.OrdinalIgnoreCase) ? $"input DWG not found or not a .dwg file: {drawing}"
        : null;

    async Task<JsonObject> Ask(Evidence source, CancellationToken stop)
    {
        var args = new JsonObject { ["target_layers"] = new JsonArray([.. layers.Select(l => JsonValue.Create(l))]), ["geometry_scope"] = scope };
        try
        {
            var answer = await engine.Run(new Order(source.Path, [new Step(Operation, args) { Answer = raw }]) { Limit = limit }, stop);
            var told = answer.Ok ? Publish(source, By(answer)) : Refused(answer);
            told["executed"] = true;
            told["engine"] = By(answer);
            told["result_ref"] = File.Exists(raw) ? raw : null;
            answer.Tell(told);
            return told;
        }
        catch (EngineFailure e)
        {
            var told = Told("BLOCKED", e.Message);
            told["error_code"] = e.Code;
            if (e.Log is { Length: > 0 }) told["log"] = e.Log;
            return told;
        }
    }

    JsonObject Refused(Answer answer)
    {
        var said = answer.Body["steps"]?[0] ?? answer.Body;
        var code = (string?)said["error_code"];
        var told = Told(code == "OPERATION_NOT_IMPLEMENTED" ? "NEEDS_BUILD" : "BLOCKED", (string?)said["error"] ?? "the engine gave no reason");
        told["error_code"] = code;
        return told;
    }

    JsonObject Publish(Evidence source, JsonObject by)
    {
        using var answer = Json.Open(raw);
        var found = answer.RootElement.GetProperty("result");
        var targets = MembershipEvidence.Targets(found);
        var shown = targets.Sum(t => (int)t!["native_visible_source_segments"]!);
        var native = Seen(raw);
        var maker = Saved(by, "display_membership_engine.json");
        var binding = Saved(MembershipEvidence.Binding(source, scope, Context, native, maker), "display_membership_binding.json");
        var oracle = Saved(MembershipEvidence.Oracle(source.Sha256, scope, Receipt, [native, maker, binding], targets), "target_population_oracle.json");

        var told = Told("PASS", "AutoCAD resolved every target segment through blocks, layer states and clips");
        told["target_population_oracle"] = oracle.Path;
        told["target_population_oracle_sha256"] = oracle.Sha256;
        told["binding_evidence"] = binding.Path;
        told["binding_evidence_sha256"] = binding.Sha256;
        told["claim_scope"] = "instrument_observation_only";
        told["downstream_experiment_guard_required"] = true;
        told["authoritative_completion_marker"] = Receipt;
        told["final_evidence_sha256"] = new JsonObject
        {
            ["source"] = source.Sha256,
            ["staged_dwg"] = source.Sha256,
            ["native_job_out"] = native.Sha256,
            ["attended_final_receipt"] = maker.Sha256,
            ["binding"] = binding.Sha256,
            ["observation_oracle"] = oracle.Sha256,
            ["native_build_manifest"] = maker.Sha256
        };
        told["native_visible_source_segments"] = shown;
        told["unresolved_xrefs"] = JsonArray.Create(found.GetProperty("unresolved_xrefs").Clone());
        return told;
    }

    Evidence Saved(JsonObject body, string name)
    {
        var path = Path.Combine(folder, name);
        Json.Save(body, path);
        return Seen(path);
    }

    static Evidence Seen(string path) => new(path, Digest.OfFile(path));

    static JsonObject By(Answer answer) => new()
    {
        ["schema"] = Names.Of("cadctl.display_membership_engine.v1"),
        ["engine"] = answer.By?.Engine,
        ["engine_sha256"] = answer.By?.EngineSha256,
        ["autocad"] = answer.By?.Autocad,
        ["autocad_version"] = answer.By?.AutocadVersion,
        ["process"] = answer.Process,
        ["milliseconds"] = answer.Milliseconds
    };
}
