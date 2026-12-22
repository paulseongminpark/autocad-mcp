using System.Text.Json;
using System.Text.Json.Nodes;
using AutocadMcp.Ir;

namespace AutocadMcp.Host;

public static class Picturing
{
    const string Overlay = "diff_overlay";

    static readonly Dictionary<string, string> Media = new() { ["png"] = "image/png", ["jpg"] = "image/jpeg", ["svg"] = "image/svg+xml", ["pdf"] = "application/pdf" };

    public static readonly Tool[] Tools =
    [
        new("cad.visual_report", "Draw a drawing's IR as a picture, or with post_ir what a change did: before, after, and after with every added or modified entity in red. Says so when a kind cannot be drawn.",
        [
            new("source_ref", Kind.Text, "Path of dwg_graph_ir.json, the one before when post_ir is given.", true, Also: ["source", "ir", "dwg"]),
            new("post_ir", Kind.Text, "Path of dwg_graph_ir.json after a change.", Also: ["post_ir_path", "post"]),
            new("kind", Kind.Text, "png, jpg, svg or pdf; diff_overlay is png and needs post_ir. An svg is always made too.", Default: "png"),
            new("artifact_id", Kind.Text, "Id recorded in the answer; the files are named before.*, after.* and overlay.*."),
            new("out_dir", Kind.Text, "Folder for the pictures."),
            new("highlight_handles", Kind.Texts, "Entities to draw in red. Without it the overlay marks what was added or modified."),
            new("route", Kind.Text, "ir_svg or ir, both drawing from the IR; nothing else is available.")
        ], Draw)
    ];

    static Task<JsonObject> Draw(Call call)
    {
        var (source, later, route, folder) = (call.Text("source_ref"), call.Maybe("post_ir"), call.Maybe("route"), call.Maybe("out_dir"));
        var kind = call.Maybe("kind") is { Length: > 0 } asked ? asked : "png";
        var id = call.Maybe("artifact_id") is { Length: > 0 } given ? given : "vis-" + Guid.NewGuid().ToString("N")[..12];

        Task<JsonObject> NoPicture(string status, string reason, string warning, string note = "no artifact (no-fake-success).")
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
            return Task.FromResult(answer);
        }

        if (kind != Overlay && !Media.ContainsKey(kind))
            return NoPicture("not_implemented", $"nothing draws kind '{kind}'", $"nothing draws kind '{kind}'; kinds drawn here: {string.Join(", ", Media.Keys)}, {Overlay}");
        if (route is not (null or "" or "ir_svg" or "ir"))
            return NoPicture("not_implemented", $"nothing draws by route '{route}'", "only the ir_svg route (also named ir) draws a picture from an IR");
        if (kind == Overlay && later is null)
            return NoPicture("blocked", "diff_overlay needs post_ir", "an overlay shows what changed between source_ref and post_ir; only source_ref was given");

        Task<JsonObject> NoRecord(string status, string name, string path, string problem) => NoPicture(status, $"{name} {problem}",
            $"{name} is not a readable dwg_graph_ir.v1 IR (no entities[]): {path}", $"no {(name == "post_ir" ? "after" : "before")} IR -> no artifact (no-fake-success).");

        var marked = call.Texts("highlight_handles") is { Length: > 0 } handles ? handles.Select(h => h.Trim().TrimStart('0').ToUpperInvariant()).ToHashSet() : null;
        if (!File.Exists(source)) return NoRecord("blocked", "source_ref", source, "not found");
        if (later is not null && !File.Exists(later)) return NoRecord("blocked", "post_ir", later, "not found");
        using var before = Comparing.Read(source, out var problem);
        if (before is null) return NoRecord("error", "source_ref", source, problem);
        using var after = later is null ? null : Comparing.Read(later, out problem);
        if (later is not null && after is null) return NoRecord("error", "post_ir", later, problem);

        folder ??= call.Services.Home.NewRun("visual_report");
        Directory.CreateDirectory(folder);
        var album = new Album(folder, kind == Overlay ? "png" : kind);
        album.Add("before", before.RootElement, after is null ? marked : null);
        if (after is not null)
        {
            call.Stop.ThrowIfCancellationRequested();
            var diff = Diff.Of(before.RootElement, after.RootElement);
            album.Add("after", after.RootElement);
            album.Add("overlay", after.RootElement, marked ?? Changed(diff));
            album.Add(diff);
        }
        if (marked is not null) album.Expect(marked.Count);

        var result = new JsonObject
        {
            ["schema"] = Names.Of("visual_artifact.v1"),
            ["artifact_id"] = id,
            ["kind"] = after is null ? kind : Overlay,
            ["status"] = album.Status,
            ["source_ref"] = source,
            ["route"] = route,
            ["media_type"] = Media[album.Kind],
            ["refs"] = album.Refs,
            ["run_dir"] = folder,
            ["diagnostics"] = album.Diagnostics,
            ["notes"] = $"real IR->{album.Kind.ToUpperInvariant()} render via ir_svg route ({(after is null ? "before" : "before/after/overlay")}); artifacts exist on disk."
        };
        if (album.Warnings.Count > 0) result["reason"] = string.Join("; ", album.Warnings);
        if (later is not null) result["post_ir"] = later;
        if (album.Size is { } size) (result["width"], result["height"]) = (size.Width, size.Height);
        return Task.FromResult(result);
    }

    static HashSet<string> Changed(JsonObject diff) =>
        [.. ((JsonArray)diff["changed_handles"]!).Where(row => (string?)row!["change"] != "removed").Select(row => (string)row!["handle"]!)];

    sealed class Album(string folder, string kind)
    {
        int red;

        public string Kind => kind;

        public string Status { get; private set; } = "ok";

        public JsonArray Refs { get; } = [];

        public PictureSize? Size { get; private set; }

        public JsonArray Warnings => (JsonArray)Diagnostics["warnings"]!;

        public JsonObject Diagnostics { get; } = new() { ["warnings"] = new JsonArray() };

        public void Add(string role, JsonElement ir, IReadOnlySet<string>? highlighted = null)
        {
            var picture = Picture.Of(ir, highlighted);
            var entities = ir.GetProperty("entities").GetArrayLength();
            var vector = Path.Combine(folder, role + ".svg");
            PictureSvg.Save(picture, vector);
            if (kind != "svg")
            {
                var file = Path.Combine(folder, $"{role}.{kind}");
                var size = kind switch { "png" => PictureRaster.SavePng(picture, file), "jpg" => PictureRaster.SaveJpeg(picture, file), _ => PicturePdf.Save(picture, file) };
                Size ??= size;
                Refs.Add((JsonNode)Ref(file, role, Media[kind]));
                if (size.Undrawn > 0) Warn($"{size.Undrawn} shapes could not be drawn into {role}.{kind}; they are in {role}.svg");
            }
            Refs.Add((JsonNode)Ref(vector, kind == "svg" ? role : "vector", Media["svg"]));
            if (entities > 0 && picture.MarkCount == 0) Warn($"no entity has geometry or a bbox to draw; {role} is blank");

            var about = new JsonObject
            {
                ["element_count"] = picture.MarkCount,
                ["viewbox"] = new JsonArray(Rounded(picture.Left), Rounded(picture.Bottom), Rounded(picture.Width), Rounded(picture.Height)),
                ["entity_count"] = entities
            };
            if (highlighted is not null) about["highlighted"] = red = picture.Figures.Count(f => f.Highlighted);
            Diagnostics[role] = about;
        }

        public void Expect(int asked)
        {
            if (red < asked) Warn($"{asked - red} of the {asked} entities to highlight are not in the picture");
        }

        public void Add(JsonObject diff)
        {
            var file = Path.Combine(folder, "cad_diff.json");
            Json.Save(diff, file);
            Refs.Add((JsonNode)Ref(file, "diff", "application/json"));
            Diagnostics["changes"] = diff["summary"]!.DeepClone();
        }

        void Warn(string text)
        {
            Status = "partial";
            Warnings.Add((JsonNode)text);
        }

        static double Rounded(double value) => Math.Round(value, 4);

        static JsonObject Ref(string path, string role, string media) =>
            new() { ["ref"] = path, ["role"] = role, ["media_type"] = media, ["byte_size"] = new FileInfo(path).Length, ["sha256"] = Digest.OfFile(path) };
    }
}
