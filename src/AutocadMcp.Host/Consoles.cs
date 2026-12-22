using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace AutocadMcp.Host;

public sealed class Consoles(Home home, int? seats = null, TimeSpan? rest = null) : IEngine
{
    static readonly TimeSpan StartLimit = TimeSpan.FromMinutes(2), Patience = TimeSpan.FromSeconds(1), Pause = TimeSpan.FromMilliseconds(20);
    readonly string family = $"autocad-mcp.{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(home.Local).ToLowerInvariant())))[..8]}.";
    readonly int most = seats ?? Number("AUTOCAD_MCP_CONSOLES", Math.Clamp(Environment.ProcessorCount / 4, 1, 4));
    readonly TimeSpan idle = rest ?? TimeSpan.FromSeconds(Number("AUTOCAD_MCP_IDLE", 600));

    public async Task<Answer> Run(Order order, CancellationToken stop)
    {
        if (order.Drawing is null ? order.AsDocument : !File.Exists(order.Drawing)) throw new EngineFailure("DRAWING_NOT_FOUND", $"no drawing at {order.Drawing}");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(order.Limit);
        try
        {
            for (var again = false; ; again = true)
            {
                using var line = await Reach(order, limit.Token);
                try { return await line.Ask(order, limit.Token) with { By = home.Autocad.Maker }; }
                catch (IOException) when (!again && !File.Exists(order.SaveAs)) { }
                catch (IOException e) { throw new EngineFailure("CONSOLE_DIED", e.Message, Log(line.Name)); }
            }
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested)
        {
            throw new EngineFailure("TIMEOUT", $"AutoCAD did not answer within {order.Limit.TotalSeconds:0} s, so its console was closed");
        }
    }

    async Task<Line> Reach(Order order, CancellationToken stop)
    {
        var mine = $"{family}{home.Autocad.Engine.Version}.{home.Autocad.At.Release}.";
        var waited = Stopwatch.StartNew();
        (Process Process, string Name)? starting = null;
        try
        {
            while (true)
            {
                var found = order.AsDocument ? starting is { } own ? Pipes(own.Name) : [] : Pipes(mine);
                foreach (var name in found)
                    if (await Line.Open(name, stop) is { } line) return line;
                if (starting is { } started)
                {
                    if (started.Process.HasExited) throw new EngineFailure("CONSOLE_DID_NOT_START", "the AutoCAD console ended before it was ready", Log(started.Name));
                    if (waited.Elapsed > StartLimit)
                    {
                        started.Process.Kill();
                        throw new EngineFailure("CONSOLE_DID_NOT_START", $"the AutoCAD console was not ready after {StartLimit.TotalSeconds:0} s", Log(started.Name));
                    }
                }
                else if (found.Length == 0 || waited.Elapsed > Patience)
                {
                    using var seat = Seat.Take(home, most);
                    if (seat is null) await Vacate(order.AsDocument ? "" : mine, stop);
                    else
                    {
                        var name = (order.AsDocument ? $"{family}document." : mine) + seat.Name;
                        starting = (seat.Serve(home, name, order.AsDocument ? Path.GetFullPath(order.Drawing!) : null, idle), name);
                        waited.Restart();
                    }
                }
                await Task.Delay(Pause, stop);
            }
        }
        finally { starting?.Process.Dispose(); }
    }

    async Task Vacate(string kept, CancellationToken stop)
    {
        foreach (var name in Pipes(family))
            if (!name.StartsWith(family + "document.", StringComparison.Ordinal) && (kept.Length == 0 || !name.StartsWith(kept, StringComparison.Ordinal)))
                using (var line = await Line.Open(name, stop))
                    if (line is not null)
                    {
                        try { await line.Retire(stop); }
                        catch (IOException) { }
                        return;
                    }
    }

    public async Task<Played> Play(Script script, CancellationToken stop)
    {
        if (!File.Exists(script.Drawing)) throw new EngineFailure("DRAWING_NOT_FOUND", $"no drawing at {script.Drawing}");
        Seat? taken;
        while ((taken = Seat.Take(home, most)) is null)
        {
            await Vacate("", stop);
            await Task.Delay(Pause, stop);
        }
        using var seat = taken;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(script.Limit);
        var clock = Stopwatch.StartNew();
        string[] opened = ["/i", Path.GetFullPath(script.Drawing)];
        using var process = seat.Start(home, script.Lines, script.Writes ? opened : [.. opened, "/readonly"]);
        int? code = null;
        try
        {
            await process.WaitForExitAsync(limit.Token);
            code = process.ExitCode;
        }
        catch (OperationCanceledException)
        {
            process.Kill();
            await process.WaitForExitAsync(CancellationToken.None);
            stop.ThrowIfCancellationRequested();
        }
        return new(code, Seat.Log(home, seat.Name), Math.Round(clock.Elapsed.TotalMilliseconds, 1));
    }

    string Log(string pipe)
    {
        var text = Seat.Log(home, pipe[(pipe.LastIndexOf('.') + 1)..]);
        return text[Math.Max(0, text.Length - 1500)..];
    }

    static string[] Pipes(string start) => [.. Directory.GetFiles(@"\\.\pipe\", start + "*").Select(p => p[@"\\.\pipe\".Length..])];

    static int Number(string name, int otherwise) => int.TryParse(Home.Setting(name), out var n) && n > 0 ? n : otherwise;
}
