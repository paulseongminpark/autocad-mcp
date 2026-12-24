using System.Text.Json;
using System.Text.Json.Nodes;

namespace AutocadMcp.Ir;

public sealed record CheckInput(string Operations, string DiffSchema)
{
    public string? Ir { get; init; }
    public string? RunDir { get; init; }
    public string? Patch { get; init; }
    public string? Diff { get; init; }
}

public static partial class Check
{
    sealed class Document : IDisposable
    {
        readonly JsonDocument? parsed;

        public string? Path { get; }
        public string? Error { get; }
        public JsonElement? Root => parsed?.RootElement;
        public bool Named => Path is not null;

        public Document(string? path)
        {
            Path = path;
            if (path is null) return;
            if (!File.Exists(path)) { Error = $"path not found: {path}"; return; }
            try
            {
                parsed = Json.Open(path);
                if (parsed.RootElement.ValueKind is JsonValueKind.Object) return;
                parsed.Dispose();
                parsed = null;
                Error = $"failed to read {path}: not a JSON object";
            }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { Error = $"failed to read {path}: {e.Message}"; }
        }

        public void Dispose() => parsed?.Dispose();
    }

    public static JsonObject Report(CheckInput input)
    {
        var folder = input.RunDir;
        using var ir = new Document(input.Ir ?? InRun(folder, "dwg_graph_ir*.json", ["", "post", "pre"], "dwg_graph_ir.json"));
        using var diff = new Document(input.Diff ?? DiffIn(folder));
        using var patch = new Document(input.Patch ?? InRun(folder, "*patch.json", [""], "cad_patch.json", "patch.json"));
        using var journal = new Document(Existing(folder, "journal.json"));
        var patching = IsPatchRun(folder, patch, diff, journal);

        JsonObject[] gates =
        [
            SchemaPresent(ir),
            CountConsistency(ir),
            ArtifactsExist(folder),
            NoOriginalWrite(ir),
            RegistryStatus(input.Operations),
            RunEvidence(folder),
            DiffSchema(diff, input.DiffSchema),
            ExpectedChanges(diff),
            NoUnrelatedChanges(diff, patch),
            PatchPolicy(patch),
            NewDrawingSaved(folder, patching),
            JournalPresent(journal, folder, patching),
            OriginalUnchanged(journal, folder, patching),
            NoFakeSuccess(ir),
            .. Postconditions(journal, folder)
        ];

        var errors = new JsonArray();
        var warnings = new JsonArray();
        if (ir.Error is not null) errors.Add((JsonNode)$"IR load: {ir.Error}");
        if (diff.Error is not null) errors.Add((JsonNode)$"diff load: {diff.Error}");
        if (patch.Error is not null) errors.Add((JsonNode)$"patch load: {patch.Error}");
        foreach (var gate in gates)
        {
            var (status, detail) = (Status(gate), (string)gate["detail"]!);
            if (detail.Length == 0) continue;
            if (status == "fail") errors.Add((JsonNode)$"[{(string)gate["id"]!}] {detail}");
            else if (status is "blocked" or "partial" or "skipped" && !Benign(gate)) warnings.Add((JsonNode)$"[{(string)gate["id"]!}] {detail}");
        }

        var artifacts = new JsonArray();
        void Artifact(string kind, string path) => artifacts.Add((JsonNode)new JsonObject { ["kind"] = kind, ["ref"] = path });
        if (ir.Root is not null) Artifact("ir_json", ir.Path!);
        if (folder is not null) Artifact("run_dir", folder);
        if (diff.Root is not null) Artifact("diff", diff.Path!);
        if (patch.Root is not null) Artifact("patch", patch.Path!);

        var report = new JsonObject
        {
            ["schema"] = Names.Of("validation_report.v1"),
            ["validation_id"] = $"val-{Guid.NewGuid().ToString("N")[..12]}",
            ["status"] = Verdict(gates),
            ["gates"] = new JsonArray(gates),
            ["errors"] = errors,
            ["warnings"] = warnings,
            ["artifacts"] = artifacts,
            ["summary"] = new JsonObject
            {
                ["gates_total"] = gates.Length,
                ["gates_passed"] = gates.Count(g => Status(g) == "pass"),
                ["gates_failed"] = gates.Count(g => Status(g) == "fail"),
                ["gates_skipped"] = gates.Count(g => Status(g) is "skipped" or "blocked"),
                ["gates_skipped_benign"] = gates.Count(Benign),
                ["gates_blocked"] = gates.Count(g => Status(g) == "blocked"),
                ["is_patch_run"] = patching
            }
        };
        if (ir.Named) report["subject_ref"] = new JsonObject { ["kind"] = "ir", ["ref"] = ir.Path };
        else if (folder is not null) report["subject_ref"] = new JsonObject { ["kind"] = "cad_result", ["ref"] = folder };
        return report;
    }

    static string Status(JsonObject gate) => (string)gate["status"]!;

    static bool Benign(JsonObject gate) => gate.ContainsKey("skip_benign");

    static string Verdict(JsonObject[] gates)
    {
        bool Required(string status) => gates.Any(g => Status(g) == status && (bool)g["required"]!);
        if (Required("fail")) return "fail";
        if (Required("blocked")) return "blocked";
        return gates.Any(g => (Status(g) is "fail" or "partial" && !(bool)g["required"]!) || (Status(g) is "blocked" or "skipped" && !Benign(g)))
            ? "partial"
            : "pass";
    }

    static JsonObject Gate(string id, string status, string description, string detail = "", JsonNode? expected = null, JsonNode? actual = null,
        string? compare = null, bool required = true, string? evidence = null)
    {
        var gate = new JsonObject { ["id"] = id, ["status"] = status, ["required"] = required, ["detail"] = detail, ["description"] = description };
        if (expected is not null) gate["expected"] = expected;
        if (actual is not null) gate["actual"] = actual;
        if (compare is not null) gate["operator"] = compare;
        if (evidence is not null) gate["evidence_ref"] = evidence;
        return gate;
    }

    static JsonObject Skip(string id, string description, string detail, string? evidence = null)
    {
        var gate = Gate(id, "skipped", description, detail, required: false, evidence: evidence);
        gate["skip_benign"] = true;
        return gate;
    }

    static string? Existing(string? folder, string name) =>
        folder is not null && File.Exists(Path.Combine(folder, name)) ? Path.Combine(folder, name) : null;

    static string? InRun(string? folder, string pattern, string[] below, params string[] preferred)
    {
        if (folder is null || !Directory.Exists(folder)) return null;
        foreach (var sub in below)
        {
            var at = Path.Combine(folder, sub);
            if (!Directory.Exists(at)) continue;
            var found = preferred.Select(name => Existing(at, name)).FirstOrDefault(p => p is not null);
            if (found is null && below.Length > 1) found = Directory.EnumerateFiles(at, pattern).Order(StringComparer.OrdinalIgnoreCase).FirstOrDefault();
            if (found is not null) return found;
        }
        return null;
    }

    static string? DiffIn(string? folder) =>
        InRun(folder, "*.json", [""], "cad_diff.json", "diff.json") ?? (folder is null || !Directory.Exists(folder) ? null
            : Directory.EnumerateFiles(folder, "*diff.json")
                .Where(p => p.EndsWith("_diff.json", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".diff.json", StringComparison.OrdinalIgnoreCase))
                .Order(StringComparer.OrdinalIgnoreCase).FirstOrDefault());

    static JsonElement At(JsonElement? owner, string name) =>
        owner is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var value) ? value : default;

    static string? Str(JsonElement value) => value.ValueKind is JsonValueKind.String ? value.GetString() : null;

    static long? Int(JsonElement value) => value.ValueKind is JsonValueKind.Number && value.TryGetInt64(out var n) ? n : null;

    static JsonNode? Copy(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Undefined or JsonValueKind.Null => null,
        JsonValueKind.Object => JsonObject.Create(value.Clone()),
        JsonValueKind.Array => JsonArray.Create(value.Clone()),
        _ => JsonValue.Create(value.Clone())
    };

    static JsonArray List(IEnumerable<string> items) => [.. items.Select(i => (JsonNode?)JsonValue.Create(i))];

    static bool SamePath(string a, string b)
    {
        static string Norm(string path) => path.Length == 0 ? path : Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return Norm(a).Equals(Norm(b), StringComparison.OrdinalIgnoreCase);
    }
}
