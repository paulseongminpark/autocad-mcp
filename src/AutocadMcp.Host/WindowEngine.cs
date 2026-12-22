using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace AutocadMcp.Host;

public sealed class WindowEngine(Home home, IWindow window)
{
    static readonly TimeSpan StartLimit = TimeSpan.FromSeconds(60), Pause = TimeSpan.FromMilliseconds(50), Goodbye = TimeSpan.FromSeconds(10);
    readonly Lazy<EngineFiles> files = new(() => home.Engines.For(window));

    public string? Build => files.Value.Build;
    static string Pipe => Home.Setting("AUTOCAD_MCP_PUMP_PIPE") ?? "autocad_mcp_cad_pump";

    public async Task<JsonObject> Read(Step step, TimeSpan limit, CancellationToken stop)
    {
        using var clock = CancellationTokenSource.CreateLinkedTokenSource(stop);
        clock.CancelAfter(limit);
        var sending = Send("CADAGENT_PUMP");
        try
        {
            using var line = await Reach(sending, clock.Token);
            var answer = await line.Ask(new Order(null, [step]) { AsDocument = true }, clock.Token);
            await Task.WhenAny(sending, Task.Delay(Goodbye, stop));
            if (answer.Body["steps"]?[0]?.DeepClone().AsObject() is not { } told) return answer.Body;
            told["build"] = answer.Body["build"]?.DeepClone();
            return told;
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { throw Silent(limit); }
        catch (IOException e) { throw new EngineFailure("PUMP_ENDED", e.Message); }
    }

    public async Task Edit(string request, string result, TimeSpan limit, CancellationToken stop)
    {
        var sending = Send($"(setq AUTOCAD_MCP_JOB_IN \"{Slashed(request)}\" AUTOCAD_MCP_JOB_OUT \"{Slashed(result)}\")", "AUTOCAD_MCP_JOB", "(setq AUTOCAD_MCP_JOB_IN nil AUTOCAD_MCP_JOB_OUT nil)");
        for (var waited = Stopwatch.StartNew(); !Written(result); await Task.Delay(Pause, stop))
        {
            if (sending.IsFaulted) await sending;
            if (waited.Elapsed > limit) throw Silent(limit);
        }
    }

    async Task<Line> Reach(Task sending, CancellationToken stop)
    {
        for (var waited = Stopwatch.StartNew(); waited.Elapsed < StartLimit; await Task.Delay(Pause, stop))
        {
            if (sending.IsFaulted) await sending;
            if (await Line.Open(Pipe, stop) is { } line) return line;
        }
        throw Silent(StartLimit);
    }

    Task Send(params string[] commands)
    {
        var engine = Slashed(files.Value.Unpack(home.Local));
        string[] load =
        [
            "(setq autocad-mcp-picked (cadr (ssgetfirst)) autocad-mcp-trusted (getvar \"TRUSTEDPATHS\") autocad-mcp-loaded (getcname \"CADAGENT_PUMP\"))",
            $"(if (not autocad-mcp-loaded) (setvar \"TRUSTEDPATHS\" (strcat autocad-mcp-trusted \";{engine}\")))",
            $"(if (not autocad-mcp-loaded) (command \"_.NETLOAD\" \"{engine}/{EngineFiles.Name}\"))",
            "(if (not autocad-mcp-loaded) (setvar \"TRUSTEDPATHS\" autocad-mcp-trusted))",
            "(if autocad-mcp-picked (sssetfirst nil autocad-mcp-picked))"
        ];
        return Task.Run(() =>
        {
            try { window.Send(string.Join('\n', [.. load, .. commands, ""])); }
            catch (COMException e) { throw new EngineFailure("SENDCOMMAND_FAILED", e.Message); }
        });
    }

    static bool Written(string file)
    {
        try { return NativeResult.Finished(file); }
        catch (IOException) { return false; }
    }

    static string Slashed(string path) => path.Replace('\\', '/');

    static EngineFailure Silent(TimeSpan limit) => new("TIMEOUT", $"the AutoCAD window did not answer within {limit.TotalSeconds:0} s");
}
