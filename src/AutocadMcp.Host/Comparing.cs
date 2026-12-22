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
        ], Changes),
        new("cad.visual_report", "Draw a drawing's IR as a picture. Says so when a kind cannot be drawn.",
        [
            new("source_ref", Kind.Text, "Path of dwg_graph_ir.json.", true, Also: ["source", "ir", "dwg"]),
            new("kind", Kind.Text, "png, jpg, svg or pdf. diff_overlay needs two IRs, which this tool does not take.", Default: "png"),
            new("artifact_id", Kind.Text, "Id recorded in the answer; the files are named before.*."),
            new("out_dir", Kind.Text, "Folder for the picture."),
            new("route", Kind.Text, "ir_svg or ir, both drawing from the IR; nothing else is available.")
        ], Draw)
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

    static JsonDocument? Read(string path, out string problem)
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

    static readonly Dictionary<string, string> Media = new() { ["png"] = "image/png", ["jpg"] = "image/jpeg", ["svg"] = "image/svg+xml", ["pdf"] = "application/pdf" };

    static Task<JsonObject> Draw(Call call)
    {
        var (source, kind, route, folder) = (call.Text("source_ref"), call.Maybe("kind") is { Length: > 0 } asked ? asked : "png", call.Maybe("route"), call.Maybe("out_dir"));
        var id = call.Maybe("artifact_id") is { Length: > 0 } given ? given : "vis-" + Guid.NewGuid().ToString("N")[..12];

        JsonObject NoPicture(string status, string reason, string warning, string note = "no artifact (no-fake-success).")
        {
            var answer = new JsonObject
            {
                ["schema"] = Names.Of("visual_artifact.v1"),
                ["artifact_id"] = id,
                ["kind"] = "other",
                ["status"] = status,
                ["reason"] = reason,
                ["source_ref"] = source,
                ["route"] = route,
                ["refs"] = new JsonArray(),
                ["diagnostics"] = new JsonObject { ["warnings"] = new JsonArray(warning) },
                ["notes"] = note
            };
            if (folder is not null) answer["run_dir"] = folder;
            return answer;
        }

        if (!Media.TryGetValue(kind, out var media))
        {
            var why = kind == "diff_overlay" ? "diff_overlay needs a second IR and a diff, which this tool does not take" : $"nothing draws kind '{kind}'";
            return Task.FromResult(NoPicture("not_implemented", why, $"{why}; kinds drawn here: {string.Join(", ", Media.Keys)}"));
        }
        if (route is not (null or "" or "ir_svg" or "ir"))
            return Task.FromResult(NoPicture("not_implemented", $"nothing draws by route '{route}'", "only the ir_svg route (also named ir) draws a picture from an IR"));

        const string noSource = "no before IR -> no artifact (no-fake-success).";
        var unreadable = $"source_ref is not a readable dwg_graph_ir.v1 IR (no entities[]): {source}";
        if (!File.Exists(source)) return Task.FromResult(NoPicture("blocked", "source_ref not found", unreadable, noSource));

        Picture picture;
        int entityCount;
        using (var document = Read(source, out var problem))
        {
            if (document is null) return Task.FromResult(NoPicture("error", $"source_ref {problem}", unreadable, noSource));
            entityCount = document.RootElement.GetProperty("entities").GetArrayLength();
            picture = Picture.Of(document.RootElement);
        }
        call.Stop.ThrowIfCancellationRequested();

        folder ??= call.Services.Home.NewRun("visual_report");
        Directory.CreateDirectory(folder);
        var warnings = new JsonArray();
        var refs = new JsonArray();
        var status = "ok";
        PictureSize? size = null;

        var vector = Path.Combine(folder, "before.svg");
        PictureSvg.Save(picture, vector);
        if (kind != "svg")
        {
            var file = Path.Combine(folder, "before." + kind);
            size = kind switch { "png" => PictureRaster.SavePng(picture, file), "jpg" => PictureRaster.SaveJpeg(picture, file), _ => PicturePdf.Save(picture, file) };
            refs.Add((JsonNode)Ref(file, "before", media));
        }
        refs.Add((JsonNode)Ref(vector, kind == "svg" ? "before" : "vector", Media["svg"]));

        if (size is { Undrawn: > 0 })
        {
            status = "partial";
            warnings.Add((JsonNode)$"{size.Undrawn} shapes could not be drawn into the {kind}; they are in before.svg");
        }
        if (entityCount > 0 && picture.MarkCount == 0)
        {
            status = "partial";
            warnings.Add((JsonNode)"no entity has geometry or a bbox to draw; the picture is blank");
        }

        var result = new JsonObject
        {
            ["schema"] = Names.Of("visual_artifact.v1"),
            ["artifact_id"] = id,
            ["kind"] = kind,
            ["status"] = status,
            ["source_ref"] = source,
            ["route"] = route,
            ["media_type"] = media,
            ["refs"] = refs,
            ["run_dir"] = folder,
            ["diagnostics"] = new JsonObject
            {
                ["warnings"] = warnings,
                ["before"] = new JsonObject
                {
                    ["element_count"] = picture.MarkCount,
                    ["viewbox"] = new JsonArray(Rounded(picture.Left), Rounded(picture.Bottom), Rounded(picture.Width), Rounded(picture.Height)),
                    ["entity_count"] = entityCount
                }
            },
            ["notes"] = $"real IR->{kind.ToUpperInvariant()} render via ir_svg route (before); artifacts exist on disk."
        };
        if (size is not null)
        {
            result["width"] = size.Width;
            result["height"] = size.Height;
        }
        return Task.FromResult(result);
    }

    static double Rounded(double value) => Math.Round(value, 4);

    static JsonObject Ref(string path, string role, string media) =>
        new() { ["ref"] = path, ["role"] = role, ["media_type"] = media, ["byte_size"] = new FileInfo(path).Length, ["sha256"] = Digest.OfFile(path) };
}
