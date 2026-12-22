using System.Text.Json.Nodes;
using AutocadMcp.Ir;

namespace AutocadMcp.Host;

public sealed class RouterExtract(Services services, RouterArguments asked)
{
    static readonly TimeSpan Limit = TimeSpan.FromMinutes(40);

    public async Task<Executed> Run(CancellationToken stop)
    {
        if (asked.InputPath.Length == 0) return new(-1, $"{RouterRoutes.Drawing} requires -InputPath <dwg>");
        if (!File.Exists(asked.InputPath)) return new(-1, $"Input DWG not found: {asked.InputPath}");
        var drawing = Path.GetFullPath(asked.InputPath);
        var folder = RouterJob.Folder(services.Home, asked, RouterRoutes.Drawing);
        var graph = Path.Combine(folder, "graph.json");
        try
        {
            var answer = await services.Engine.Run(new Order(drawing, [new Step("inspect.database.graph") { Answer = graph }, new Step("inspect.dynblock.references")]) { Limit = Limit }, stop);
            var steps = answer.Body["steps"] as JsonArray;
            if ((string?)steps?[0]?["status"] != "ok") return Failed((string?)(steps?[0] ?? answer.Body)["error_code"], (string?)(steps?[0] ?? answer.Body)["error"]);
            var extract = Path.Combine(folder, "extract.json");
            JsonObject summary;
            await using (var to = File.Create(extract))
                summary = Extract.Write(new GraphAnswer(await File.ReadAllBytesAsync(graph, stop)), drawing, Named(steps[1]), to);
            return new(0, new JsonObject
            {
                ["status"] = "ok",
                ["mode"] = asked.ExtractMode,
                ["engine"] = services.Home.Autocad.Console,
                ["input"] = drawing,
                ["extract_json"] = extract,
                ["extract_summary"] = summary
            });
        }
        catch (EngineFailure e) { return Failed(e.Code, e.Message); }
        finally { File.Delete(graph); }

        Executed Failed(string? code, string? why) =>
            new(-3, new JsonObject { ["status"] = "all_engines_failed", ["mode"] = asked.ExtractMode, ["input"] = drawing, ["error_code"] = code, ["detail"] = why });
    }

    static Dictionary<string, string> Named(JsonNode? step) =>
        step?["result"]?["references"] is JsonArray references
            ? references.ToDictionary(r => (string)r!["handle"]!, r => (string)r!["block_name"]!)
            : [];
}
