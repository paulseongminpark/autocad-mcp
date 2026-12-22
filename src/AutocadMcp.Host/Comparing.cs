using System.Text.Json;
using System.Text.Json.Nodes;
using AutocadMcp.Ir;

namespace AutocadMcp.Host;

public static class Comparing
{
    public static readonly Tool[] Tools =
    [
        new("cad.diff_before_after", "What changed between two drawings' IRs: added, removed and modified entities, layers and blocks.",
        [
            new("pre_ir", Kind.Text, "Path of dwg_graph_ir.json before.", true, Also: ["pre_ir_path", "pre"]),
            new("post_ir", Kind.Text, "Path of dwg_graph_ir.json after.", true, Also: ["post_ir_path", "post"]),
            new("out", Kind.Text, "Folder to write cad_diff.json to.")
        ], Changes)
    ];

    static Task<JsonObject> Changes(Call call)
    {
        var (pre, post, output) = (call.Text("pre_ir"), call.Text("post_ir"), call.Maybe("out"));
        if (!File.Exists(pre) || !File.Exists(post))
            return Task.FromResult(NoDiff("blocked", "pre_ir or post_ir file not found", pre, post));

        using var before = Read(pre, out var beforeProblem);
        if (before is null) return Task.FromResult(NoDiff("error", $"pre_ir {beforeProblem}", pre, post));
        using var after = Read(post, out var afterProblem);
        if (after is null) return Task.FromResult(NoDiff("error", $"post_ir {afterProblem}", pre, post));
        call.Stop.ThrowIfCancellationRequested();

        var result = Diff.ByHandle(before.RootElement, after.RootElement);
        var definitions = (JsonArray)Diff.Blocks(before.RootElement, after.RootElement)["per_def"]!;
        result["block_changes"] = new JsonArray([.. definitions.Where(Changed).Select(row => row!.DeepClone())]);
        if (output is not null)
        {
            var saved = Path.Combine(output, "cad_diff.json");
            Json.Save(result, saved);
            result["diff_ref"] = saved;
        }
        return Task.FromResult(result);
    }

    public static JsonNode? Compare(string before, string after, string saveTo)
    {
        using var left = Read(before, out var problem) ?? throw new InvalidDataException($"the IR before {problem}");
        using var right = Read(after, out problem) ?? throw new InvalidDataException($"the IR after {problem}");
        var diff = Diff.ByHandle(left.RootElement, right.RootElement);
        Json.Save(diff, saveTo);
        return diff["summary"]!.DeepClone();
    }

    static bool Changed(JsonNode? row) =>
        (int)row!["added"]! + (int)row["removed"]! + (int)row["modified"]! > 0 || row["missing_side"] is not null;

    public static JsonDocument? Read(string path, out string problem)
    {
        JsonDocument document;
        try { document = Json.Open(path); }
        catch (JsonException e)
        {
            problem = $"is not valid JSON (line {e.LineNumber + 1}): {path}";
            return null;
        }
        problem = $"is not a dwg_graph_ir.v1 IR (no entities[]): {path}";
        if (document.RootElement.ValueKind is JsonValueKind.Object && document.RootElement.TryGetProperty("entities", out var entities) && entities.ValueKind is JsonValueKind.Array)
            return document;
        document.Dispose();
        return null;
    }

    static JsonObject NoDiff(string status, string reason, string pre, string post) =>
        new() { ["schema"] = Names.Of("cad_diff.v1"), ["status"] = status, ["reason"] = reason, ["pre_ir"] = pre, ["post_ir"] = post };
}
