using System.Text.Json;
using System.Text.Json.Nodes;

namespace AutocadMcp.Ir;

public static partial class Check
{
    static JsonObject DiffSchema(Document diff, string schemaPath)
    {
        const string id = "cad_diff_schema", about = "the diff parses and conforms to cad_diff.v1";
        var wanted = Names.Of("cad_diff.v1");
        if (!diff.Named) return Skip(id, about, "no diff supplied; cad_diff schema gate skipped");
        if (diff.Root is not { } root) return Gate(id, "fail", about, $"diff could not be loaded: {diff.Error}", wanted, compare: "exists", evidence: diff.Path);
        using var schema = new Document(schemaPath);
        if (schema.Root is not { } rules) return Gate(id, "blocked", about, $"schema could not be loaded: {schema.Error}", wanted, evidence: schemaPath);
        var tag = At(root, "schema");
        var problems = new List<string>();
        if (!Names.Is(Str(tag), "cad_diff.v1")) problems.Add($"schema tag={Str(tag) ?? "none"} != {wanted}");
        if (Violation(root, rules, rules, "") is { } violation) problems.Add($"schema violation: {violation}");
        return Gate(id, problems.Count == 0 ? "pass" : "fail", about,
            problems.Count == 0 ? $"validated against {Path.GetFileName(schemaPath)}" : string.Join("; ", problems), wanted, Copy(tag), "eq", evidence: diff.Path);
    }

    static JsonObject ExpectedChanges(Document diff)
    {
        const string id = "diff_expected_changes", about = "the diff records at least one created, modified or deleted entity or table record";
        if (!diff.Named) return Skip(id, about, "no diff supplied; expected-changes gate skipped");
        if (diff.Root is not { } root) return Gate(id, "blocked", about, $"diff could not be loaded: {diff.Error}", ">=1 change", compare: "ge", evidence: diff.Path);
        var summary = At(root, "summary");
        long created, modified, deleted;
        if (Int(At(summary, "added")) is { } a && Int(At(summary, "modified")) is { } m && Int(At(summary, "removed")) is { } r)
            (created, modified, deleted) = (a, m, r);
        else
        {
            var changes = Changes(root).Select(c => c.Kind).ToList();
            (created, modified, deleted) = (changes.Count(k => k == "added"), changes.Count(k => k == "modified"), changes.Count(k => k == "removed"));
        }
        var elsewhere = Elsewhere.Select(place => (place.Name, Count: Int(At(summary, place.Key)) ?? 0)).Where(p => p.Count > 0 || p.Name == "tables").ToArray();
        var total = created + modified + deleted + elsewhere.Sum(p => p.Count);
        var measured = new JsonObject { ["created"] = created, ["modified"] = modified, ["deleted"] = deleted };
        foreach (var (name, count) in elsewhere) measured[name] = count;
        measured["total"] = total;
        return Gate(id, total >= 1 ? "pass" : "fail", about,
            total >= 1 ? $"{total} change(s): +{created} ~{modified} -{deleted}{string.Concat(elsewhere.Where(p => p.Count > 0).Select(p => $", {p.Count} in {p.Name}"))}" : "diff has zero changes: the patch produced no effect",
            ">=1 change", measured, "ge", evidence: diff.Path);
    }

    static readonly (string Key, string Name)[] Elsewhere = [("table_changes", "tables"), ("block_changes", "blocks"), ("paperspace_changes", "paperspace")];

    static IEnumerable<(string? Kind, string? Handle)> Changes(JsonElement diff, string within = "changed_handles") =>
        At(diff, within) is { ValueKind: JsonValueKind.Array } list
            ? list.EnumerateArray().Select(c => (Str(At(c, "change")), Str(At(c, "handle"))))
            : [];

    static IEnumerable<string>? Declared(JsonElement? patch)
    {
        if (At(patch, "operations") is not { ValueKind: JsonValueKind.Array } operations) return null;
        var named = new List<string>();
        var any = false;
        foreach (var args in operations.EnumerateArray().Select(o => At(o, "args")))
        {
            if (Str(At(args, "handle")) is { } one) { named.Add(one); any = true; }
            var many = At(args, "handles");
            if (many.ValueKind is not JsonValueKind.Array) continue;
            foreach (var handle in many.EnumerateArray().Select(Str).OfType<string>()) { named.Add(handle); any = true; }
        }
        return any ? named : null;
    }

    static string[] ExpectedPropagated(JsonElement? patch) =>
        At(patch, "expected_propagated") is { ValueKind: JsonValueKind.Array } list
            ? list.EnumerateArray().Select(Str).OfType<string>().Select(h => h.ToUpperInvariant()).Distinct().Order(StringComparer.Ordinal).ToArray()
            : [];

    static JsonObject NoUnrelatedChanges(Document diff, Document patch)
    {
        const string id = "no_unrelated_changes", about = "modified or deleted handles are ones the patch declares (informational without a declaration)";
        if (!diff.Named) return Skip(id, about, "no diff supplied; unrelated-changes gate skipped");
        if (diff.Root is not { } root) return Gate(id, "blocked", about, $"diff could not be loaded: {diff.Error}", required: false, evidence: diff.Path);
        var touched = Changes(root).Concat(Changes(root, "paperspace_changes")).Where(c => c.Kind is "modified" or "removed" && c.Handle is not null)
            .Select(c => c.Handle!.ToUpperInvariant()).Distinct().Order(StringComparer.Ordinal).ToArray();
        if (Declared(patch.Root) is not { } handles)
            return Gate(id, "pass", about, $"informational: {touched.Length} modified/removed handle(s); no declared per-handle expectation to enforce",
                "informational (no per-handle expectation declared)", new JsonObject { ["modified_or_removed"] = List(touched) }, "eq", false, diff.Path);
        var declared = handles.Select(h => h.ToUpperInvariant()).Distinct().Order(StringComparer.Ordinal).ToArray();
        var expectedPropagated = ExpectedPropagated(patch.Root);
        var propagated = touched.Except(declared).Intersect(expectedPropagated).ToArray();
        var unrelated = touched.Except(declared).Except(propagated).ToArray();
        var expected = new JsonObject { ["within_declared_handles"] = List(declared) };
        if (expectedPropagated.Length > 0) expected["expected_propagated"] = List(expectedPropagated);
        var actual = new JsonObject { ["modified_or_removed"] = List(touched), ["unrelated"] = List(unrelated) };
        if (propagated.Length > 0) actual["propagated"] = List(propagated);
        var message = unrelated.Length == 0
            ? (propagated.Length == 0
                ? "all modified/removed handles are within the patch's declared set"
                : $"all modified/removed handles are within the patch's declared set ({propagated.Length} propagated)")
            : $"patch touched handles it did not declare: {string.Join(", ", unrelated)}";
        return Gate(id, unrelated.Length == 0 ? "pass" : "fail", about, message, expected, actual, "eq", false, diff.Path);
    }

    static JsonObject PatchPolicy(Document patch)
    {
        const string id = "patch_policy", about = "the patch declares a staged copy and never targets the original";
        if (!patch.Named) return Skip(id, about, "no patch supplied; patch-policy gate skipped");
        if (patch.Root is not { } root) return Gate(id, "fail", about, $"patch could not be loaded: {patch.Error}", compare: "eq", evidence: patch.Path);
        var policy = At(root, "policy");
        var copy = At(policy, "staged_copy").ValueKind is JsonValueKind.True;
        var mode = Str(At(policy, "write_mode")) ?? "write_copy";
        var allowed = At(policy, "allow_original_write").ValueKind is JsonValueKind.True;
        var onOriginal = allowed || mode is "write_original" or "live_edit";
        var target = At(root, "target_dwg");
        var (staged, original) = (Str(At(target, "staged_path")), Str(At(target, "original_path")));
        var distinct = !string.IsNullOrWhiteSpace(staged) && (original is null || !SamePath(staged, original));
        var problems = new List<string>();
        if (!copy) problems.Add("policy.staged_copy != true");
        if (onOriginal) problems.Add($"write level targets the original (write_mode={mode}, allow_original_write={(allowed ? "true" : "false")})");
        if (!distinct) problems.Add("staged_path missing or equals original_path");
        return Gate(id, problems.Count == 0 ? "pass" : "fail", about, problems.Count == 0 ? "staged write, original protected" : string.Join("; ", problems),
            new JsonObject { ["staged_copy"] = true, ["allow_original_write"] = false },
            new JsonObject { ["staged_copy"] = Copy(At(policy, "staged_copy")), ["write_mode"] = mode, ["allow_original_write"] = allowed, ["staged_path"] = staged, ["original_path"] = original },
            "eq", evidence: patch.Path);
    }
}
