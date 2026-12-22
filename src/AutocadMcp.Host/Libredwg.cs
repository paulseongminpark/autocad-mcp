using System.Text.Json.Nodes;

namespace AutocadMcp.Host;

public static class Libredwg
{
    static readonly TimeSpan Limit = TimeSpan.FromMinutes(2);

    public static string? Program => Programs.Find("dwgread", Home.Setting("AUTOCAD_MCP_LIBREDWG"), @"D:\10_data\25_toolkits\libredwg\bin", @"C:\msys64\mingw64\bin", @"C:\msys64\ucrt64\bin");

    public static async Task<Executed> Run(string? program, string drawing, Func<string> folder, CancellationToken stop)
    {
        var answer = new JsonObject { ["route"] = RouterRoutes.Libredwg, ["status"] = "error", ["input"] = drawing };
        if (drawing.Length == 0) return Failed(4, "input_required", $"{RouterRoutes.Libredwg} requires -InputPath <dwg>");
        if (!File.Exists(drawing)) return Failed(4, "input_not_found", drawing);
        if (program is null)
        {
            answer["status"] = "unavailable";
            answer["missing_tool"] = "dwgread";
            return new(3, answer);
        }
        var run = folder();
        answer["run_dir"] = run;
        answer["tool"] = program;
        foreach (var (format, file) in ((string, string)[])[("JSON", "libredwg_extract.json"), ("DXF", "libredwg_export.dxf")])
        {
            var made = Path.Combine(run, file);
            var ran = await Programs.Run(program, ["-O", format, "-o", made, drawing], Limit, stop);
            if (ran.ExitCode != 0 || !File.Exists(made)) return Failed(5, $"libredwg_{format.ToLowerInvariant()}_failed", $"dwgread exit {ran.ExitCode}: {ran.Errors.Trim()}");
            answer[$"{format.ToLowerInvariant()}_output"] = made;
        }
        answer["status"] = "ok";
        return new(0, answer);

        Executed Failed(int code, string error, string detail)
        {
            answer["error"] = error;
            answer["detail"] = detail;
            return new(code, answer);
        }
    }
}
