using System.Text;
using System.Text.Json.Nodes;
using AutocadMcp.Ir;

namespace AutocadMcp.Host;

public sealed class RouterScript(Services services, RouterArguments asked)
{
    const int Shown = 6;

    public async Task<Executed> OnCopy(CancellationToken stop)
    {
        if (Missing() is { } missing) return missing;
        if (!File.Exists(asked.Script)) return Required($"-Script not found: {asked.Script}");
        var folder = services.Home.NewRun(RouterRoutes.Drawing);
        var copy = Copy(Path.Combine(folder, "input" + Original.Extension(asked.InputPath)));
        var script = Path.Combine(folder, "job.scr");
        FileCopy.ByReading(asked.Script, script);
        var told = new JsonObject { ["mode"] = "custom_script", ["staged_input"] = copy, ["script"] = script };
        try { return Told(await Play(copy, [], stop), "custom_script", folder, told); }
        catch (EngineFailure e) { return Failed(e, "custom_script", told); }
    }

    public async Task<Executed> OnOriginal(CancellationToken stop)
    {
        if (!File.Exists(asked.InputPath)) return new(-1, "write_original requires -InputPath <existing.dwg>");
        if (!File.Exists(asked.Script)) return Required("write_original/coreconsole mode requires -Script <file.scr>. The script is responsible for SAVE/QSAVE when mutation should persist.");
        var folder = services.Home.NewRun($"{RouterRoutes.Drawing}_write_original");
        var script = Path.Combine(folder, "write_original_job.scr");
        FileCopy.ByReading(asked.Script, script);
        var drawing = Path.GetFullPath(asked.InputPath);
        var told = new JsonObject { ["host"] = "accoreconsole_original_input", ["write_mode"] = "write_original", ["input"] = drawing, ["script"] = script, ["save_command_issued"] = false };
        try
        {
            var original = new Original(drawing, folder);
            var copy = Copy(original.Beside());
            try
            {
                var played = await Play(copy, ["(setvar \"ISAVEBAK\" 0)"], stop);
                if (played.ExitCode == 0 && Digest.OfFile(copy) != original.Sha256)
                {
                    var backup = original.Backup();
                    await original.Replace(copy, backup, services.Engine, stop);
                    told["save_command_issued"] = true;
                    told["backup"] = backup;
                }
                return Told(played, "write_original_script", folder, told);
            }
            finally { original.PutAside(copy); }
        }
        catch (EngineFailure e) { return Failed(e, "write_original_script", told); }
    }

    public static string Tail(string text) => string.Join(" | ", text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).TakeLast(Shown));

    public static string[] Lines(string file)
    {
        var lines = Decode(File.ReadAllBytes(file)).ReplaceLineEndings("\n").Split('\n');
        return lines is [.. var all, ""] ? all : lines;
    }

    static string Decode(byte[] bytes)
    {
        try
        {
            using var reader = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false, true), true);
            return reader.ReadToEnd();
        }
        catch (DecoderFallbackException) { return CodePagesEncodingProvider.Instance.GetEncoding(0)!.GetString(bytes); }
    }

    Executed? Missing() =>
        asked.InputPath.Length == 0 ? new(-1, $"{RouterRoutes.Drawing} requires -InputPath <dwg>")
        : !File.Exists(asked.InputPath) ? new(-1, $"Input DWG not found: {asked.InputPath}")
        : null;

    static Executed Required(string detail) => new(-10, new JsonObject { ["status"] = "SCRIPT_REQUIRED", ["detail"] = detail });

    string Copy(string to)
    {
        FileCopy.ByReading(asked.InputPath, to);
        return to;
    }

    Task<Played> Play(string drawing, string[] before, CancellationToken stop) =>
        services.Engine.Play(new Script(drawing, [.. before, .. Lines(asked.Script)]) { Writes = true, Limit = asked.ScriptLimit }, stop);

    static Executed Failed(EngineFailure why, string name, JsonObject told)
    {
        (told["status"], told["error_code"], told["detail"]) = ($"{name}_failed", why.Code, why.Message);
        return new(-3, told);
    }

    static Executed Told(Played played, string name, string folder, JsonObject told)
    {
        var output = Path.Combine(folder, "accoreconsole_stdout.txt");
        File.WriteAllText(output, played.Output);
        told["status"] = $"{name}_{played.ExitCode switch { 0 => "ran", null => "timed_out", _ => "failed" }}";
        told["stdout_tail"] = Tail(played.Output);
        told["stdout_file"] = output;
        return new(played.ExitCode ?? -2, told);
    }
}
