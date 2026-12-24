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
        var graph = Path.Combine(folder, $"graph.{Guid.NewGuid().ToString("N")[..8]}.json");
        try
        {
            var answer = await services.Engine.Run(new Order(drawing, [new Step("inspect.database.graph") { Answer = graph }]) { Limit = Limit }, stop);
            var said = answer.Body["steps"]?[0] ?? answer.Body;
            var read = File.Exists(graph) ? new GraphAnswer(await File.ReadAllBytesAsync(graph, stop)) : null;
            if (read is not { HasEntities: true }) return Failed((string?)said["error_code"], (string?)said["error"], answer);
            var extract = Path.Combine(folder, "extract.json");
            var (summary, incomplete) = Extract.Save(read, drawing, extract);
            var told = new JsonObject
            {
                ["status"] = incomplete.Length == 0 ? "ok" : "partial",
                ["mode"] = asked.ExtractMode,
                ["engine"] = answer.By?.Autocad,
                ["input"] = drawing,
                ["extract_json"] = extract,
                ["extract_summary"] = summary,
                ["incomplete_entities"] = new JsonArray([.. incomplete.Select(h => JsonValue.Create(h))])
            };
            answer.Tell(told);
            return new(0, told);
        }
        catch (EngineFailure e) { return Failed(e.Code, e.Message); }
        finally { File.Delete(graph); }

        Executed Failed(string? code, string? why, Answer? answer = null)
        {
            var told = new JsonObject { ["status"] = "all_engines_failed", ["mode"] = asked.ExtractMode, ["input"] = drawing, ["error_code"] = code, ["detail"] = why };
            answer?.Tell(told);
            return new(-3, told);
        }
    }
}
