using System.Text.Json;
using System.Text.Json.Nodes;

namespace AutocadMcp.Ir;

public static partial class Check
{
    static readonly string[] Wired = ["inspect.database.summary", "inspect.entity.count"];
    static readonly string[] InspectFiles = ["cad_job.json", "cad_result.json", "dwg_graph_ir.json"];
    static readonly string[] PatchFiles = ["patch.json", "cad_diff.json", "journal.json", "staged_output.dwg"];

    static bool IsPatchRun(string? folder, Document patch, Document diff, Document journal) =>
        patch.Root is not null || diff.Root is not null || journal.Root is not null
        || ((string[])["staged_input.dwg", "staged_output.dwg", "cad_patch.json", "patch.json"]).Any(name => Existing(folder, name) is not null);

    static JsonObject ArtifactsExist(string? folder)
    {
        const string id = "required_artifacts_exist", about = "the run folder contains the expected artifacts (inspect or patch run)";
        if (folder is null) return Skip(id, about, "no run_dir supplied; artifact gate skipped");
        if (!Directory.Exists(folder)) return Gate(id, "fail", about, $"run_dir not found: {folder}", List(InspectFiles), compare: "exists", evidence: folder);
        var required = Existing(folder, "patch.json") is null ? InspectFiles : PatchFiles;
        var missing = required.Where(name => Existing(folder, name) is null).ToArray();
        return Gate(id, missing.Length == 0 ? "pass" : "fail", about, missing.Length == 0 ? "" : $"missing artifacts: {string.Join(", ", missing)}",
            List(required), List(required.Except(missing).Order(StringComparer.Ordinal)), "exists", evidence: folder);
    }

    static JsonObject RegistryStatus(string path)
    {
        const string id = "registry_status_consistency", about = "wired baseline operations are present and implemented in operations.v2.json";
        using var registry = new Document(path);
        if (registry.Root is not { } root) return Gate(id, "blocked", about, registry.Error!, List(Wired), compare: "exists", evidence: path);
        var operations = At(root, "operations");
        if (operations.ValueKind is not JsonValueKind.Array) return Gate(id, "fail", about, "operations.v2.json has no operations[] list", evidence: path);
        var statuses = operations.EnumerateArray().Where(o => Str(At(o, "id")) is not null)
            .GroupBy(o => Str(At(o, "id"))!).ToDictionary(g => g.Key, g => Str(At(g.Last(), "status")));
        var bad = Wired.Where(op => statuses.GetValueOrDefault(op) != "implemented").Select(op => $"{op}={statuses.GetValueOrDefault(op) ?? "absent"}").ToArray();
        var actual = new JsonObject
        {
            ["wired_total"] = statuses.Values.Count(s => s == "implemented"),
            ["required_ops_status"] = new JsonObject(Wired.Select(op => KeyValuePair.Create(op, (JsonNode?)JsonValue.Create(statuses.GetValueOrDefault(op)))))
        };
        return Gate(id, bad.Length == 0 ? "pass" : "fail", about, bad.Length == 0 ? "" : $"wired-baseline ops not implemented: {string.Join(", ", bad)}",
            actual: actual, compare: "eq", evidence: path);
    }

    static JsonObject RunEvidence(string? folder)
    {
        const string id = "run_folder_completeness", about = "the run folder captured stdout/stderr evidence for the external command";
        var wanted = List(["stdout", "stderr"]);
        if (folder is null) return Skip(id, about, "no run_dir supplied; completeness gate skipped");
        if (!Directory.Exists(folder)) return Gate(id, "fail", about, $"run_dir not found: {folder}", wanted, compare: "exists", evidence: folder);
        static IEnumerable<string> Names(string at) => Directory.EnumerateFileSystemEntries(at).Select(p => Path.GetFileName(p));
        var top = Names(folder).ToArray();
        var all = top.Concat(Directory.EnumerateDirectories(folder).SelectMany(Names)).ToArray();
        var missing = new[] { "stdout", "stderr" }.Where(kind => !all.Any(n => n.StartsWith(kind, StringComparison.OrdinalIgnoreCase))).Select(kind => kind + "*").ToArray();
        var captured = top.Where(n => n.StartsWith("stdout", StringComparison.OrdinalIgnoreCase) || n.StartsWith("stderr", StringComparison.OrdinalIgnoreCase));
        return Gate(id, missing.Length == 0 ? "pass" : "fail", about, missing.Length == 0 ? "" : $"missing run evidence: {string.Join(", ", missing)}",
            wanted, List(captured.Order(StringComparer.Ordinal)), "exists", false, folder);
    }

    static JsonObject NewDrawingSaved(string? folder, bool patching)
    {
        const string id = "staged_copy_used", about = "the patch run saved its result as a new drawing (staged_output.dwg)";
        if (folder is null) return Skip(id, about, "no run_dir supplied; staged-copy gate skipped");
        if (!patching) return Skip(id, about, "run_dir is not a patch run; staged-copy gate skipped", folder);
        var saved = Existing(folder, "staged_output.dwg") is not null;
        return Gate(id, saved ? "pass" : "fail", about, saved ? "the result is in a new drawing" : "missing: staged_output.dwg",
            List(["staged_output.dwg"]), List(saved ? ["staged_output.dwg"] : []), "exists", evidence: folder);
    }

    static JsonObject JournalPresent(Document journal, string? folder, bool patching)
    {
        const string id = "journal_present", about = "the patch run folder records a journal.json";
        if (folder is null || !patching) return Skip(id, about, "not a patch run; journal gate skipped", folder);
        return journal.Root is null
            ? Gate(id, "fail", about, "patch run folder has no readable journal.json", "journal.json", compare: "exists", evidence: folder)
            : Gate(id, "pass", about, "journal.json present", "journal.json", "present", "exists", evidence: folder);
    }

    static JsonObject OriginalUnchanged(Document journal, string? folder, bool patching)
    {
        const string id = "original_dwg_unchanged", about = "the journal records original.sha256_before == original.sha256_after";
        if (folder is null || !patching) return Skip(id, about, "not a patch run; original-unchanged gate skipped", folder);
        if (journal.Root is not { } root) return Skip(id, about, "no journal.json; original-unchanged gate skipped (see journal_present)", folder);
        var original = At(root, "original");
        var (before, after) = (Str(At(original, "sha256_before")), Str(At(original, "sha256_after")));
        if (before is null && after is null) return Skip(id, about, "journal records no original sha256 before/after; original-unchanged gate skipped", folder);
        var same = before is not null && before == after;
        return Gate(id, same ? "pass" : "fail", about,
            same ? "original DWG sha256 unchanged across the patch" : "original DWG sha256 CHANGED (before != after): the read-only rule was broken",
            new JsonObject { ["sha256_before == sha256_after"] = true }, new JsonObject { ["before"] = before, ["after"] = after }, "eq", evidence: folder);
    }

    static IEnumerable<JsonObject> Postconditions(Document journal, string? folder)
    {
        var records = At(journal.Root, "postconditions");
        if (records.ValueKind is not JsonValueKind.Array || records.GetArrayLength() == 0) yield break;
        var all = records.EnumerateArray().ToList();
        var failed = all.Where(r => Str(At(r, "status")) == "fail").ToList();
        var unknown = all.Where(r => Str(At(r, "status")) is not ("pass" or "fail")).ToList();
        var status = failed.Count > 0 ? "fail" : unknown.Count > 0 ? "skipped" : "pass";
        static string Plain(JsonElement v) => v.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ? "" : v.ValueKind is JsonValueKind.String ? v.GetString()! : v.GetRawText();
        var said = (failed.Count > 0 ? failed : unknown).Select(r =>
            $"{string.Join(' ', new[] { "subject", "op", "value" }.Select(k => Plain(At(r, k))).Where(t => t.Length > 0))} "
            + (Str(At(r, "status")) == "fail" ? $"(actual {Plain(At(r, "actual"))})" : $"({Plain(At(r, "reason"))})"));
        var detail = failed.Count + unknown.Count > 0 ? string.Join("; ", said) : $"{all.Count} postcondition(s) hold";
        yield return Gate("postconditions_met", status, "every postcondition declared by the patch holds after it ran", detail,
            all.Count, all.Count - failed.Count - unknown.Count, "eq", status != "skipped", folder);
    }
}
