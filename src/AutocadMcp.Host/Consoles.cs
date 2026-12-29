using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using AutocadMcp.Ir;

namespace AutocadMcp.Host;

public sealed class Consoles(Home home, int? seats = null, TimeSpan? rest = null) : IEngine
{
    static readonly TimeSpan StartLimit = TimeSpan.FromMinutes(2), Patience = TimeSpan.FromSeconds(1), Pause = TimeSpan.FromMilliseconds(20), Unclaimed = TimeSpan.FromSeconds(30);
    const int LongestPath = 260, LongestIdle = int.MaxValue / 1000;

    readonly string family = $"autocad-mcp.{Short(Path.GetFullPath(home.Local).ToLowerInvariant())}.";
    readonly int most = seats ?? Number("AUTOCAD_MCP_CONSOLES", Math.Clamp(Environment.ProcessorCount / 4, 1, 4));
    readonly TimeSpan idle = rest ?? TimeSpan.FromSeconds(Math.Min(Number("AUTOCAD_MCP_IDLE", 600), LongestIdle));

    public async Task<Answer> Run(Order order, CancellationToken stop)
    {
        if (order.Drawing is null ? order.AsDocument : !File.Exists(order.Drawing)) throw new EngineFailure("DRAWING_NOT_FOUND", $"no drawing at {order.Drawing}");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(order.Limit);
        var (reached, died, answered) = (false, false, false);
        var mended = order.Drawing is { } given && !SectionList.IsSound(given) ? SectionList.Mended(given) : null;
        try
        {
            for (var again = false; ; again = true)
            {
                using var line = await Reach(order, limit.Token);
                reached = true;
                try
                {
                    var answer = await line.Ask(order, limit.Token);
                    answered = order.AsDocument || !answer.NeedsDocument;
                    if (answered && mended is not null) answer.Warn(mended);
                    if (answered) return (died ? answer.Warn(Answer.Restarted) : answer) with { By = home.Autocad.Maker };
                    order = order with { AsDocument = true };
                }
                catch (IOException) when (!again && !File.Exists(order.SaveAs)) { died = true; }
                catch (IOException e) { throw new EngineFailure("CONSOLE_DIED", e.Message, Seat.End(home, line.Name)); }
            }
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested)
        {
            if (order.Drawing is { } drawing) await FileCopy.Released(drawing);
            throw new EngineFailure("TIMEOUT", reached ? $"AutoCAD did not answer within {order.Limit.TotalSeconds:0} s, so its console was closed" : $"no AutoCAD console was free within {order.Limit.TotalSeconds:0} s");
        }
        finally
        {
            if (!answered) foreach (var step in order.Steps) if (step.Answer is { } file) await Drop(file, NativeResult.Finished);
            if (order.Draft is { } draft) await Drop(draft);
        }
    }

    static async Task Drop(string made, Func<string, bool>? keeps = null)
    {
        await FileCopy.Released(made);
        if (keeps?.Invoke(made) != true) File.Delete(made);
    }

    static string Openable(string drawing) =>
        OleFrameRecords.Unreadable(drawing) is { } reason ? throw new EngineFailure("DRAWING_NOT_OPENED", reason)
        : Path.GetFullPath(drawing) is { Length: < LongestPath } path ? path
        : throw new EngineFailure("DRAWING_NOT_OPENED", $"AutoCAD opens no document whose path has {LongestPath} characters or more; copy the drawing to a shorter path: {drawing}");

    async Task<Line> Reach(Order order, CancellationToken stop)
    {
        var mine = $"{family}{home.Autocad.Engine.Version}.{home.Autocad.At.Release}.{Short(Fonts.Seen(home.Autocad.At, order.Drawing))}.";
        var waited = Stopwatch.StartNew();
        Seat? own = null;
        try
        {
            while (true)
            {
                var found = order.AsDocument ? own is null ? [] : [.. Pipes(own.Pipe).Where(own.Pipe.Equals)] : Pipes(mine);
                foreach (var name in found)
                    if (await Line.Open(name, stop) is { } line)
                    {
                        own?.LetGo();
                        return line;
                    }
                if (own is { Ended: true })
                {
                    if (!own.WasReady) throw order.AsDocument
                        ? new EngineFailure("DRAWING_NOT_OPENED", $"AutoCAD ended while it opened {order.Drawing}", Seat.End(home, own.Pipe))
                        : new EngineFailure("CONSOLE_DID_NOT_START", "the AutoCAD console ended before it was ready", Seat.End(home, own.Pipe));
                    own.Dispose();
                    own = null;
                }
                else if (own is { WasReady: true } && !order.AsDocument)
                {
                    own.LetGo();
                    own.Dispose();
                    own = null;
                    waited.Restart();
                }
                else if (own is not null && waited.Elapsed > StartLimit)
                    throw new EngineFailure("CONSOLE_DID_NOT_START", $"the AutoCAD console was not ready after {StartLimit.TotalSeconds:0} s", Seat.End(home, own.Pipe));
                else if (own is null && (found.Length == 0 || waited.Elapsed > Patience))
                {
                    own = Seat.Take(home, most);
                    if (own is null) await Vacate(order.AsDocument ? "" : mine, stop);
                    else
                    {
                        own.Serve(order.AsDocument ? $"{family}document." : mine, order.AsDocument ? Openable(order.Drawing!) : null, order.AsDocument ? Unclaimed : idle);
                        waited.Restart();
                    }
                }
                await Task.Delay(Pause, stop);
            }
        }
        finally { own?.Dispose(); }
    }

    async Task Vacate(string kept, CancellationToken stop)
    {
        foreach (var name in Pipes(family))
            if (!name.StartsWith(family + "document.", StringComparison.Ordinal) && (kept.Length == 0 || !name.StartsWith(kept, StringComparison.Ordinal)))
                using (var line = await Line.Open(name, stop))
                    if (line is not null)
                    {
                        await line.Retire(stop);
                        return;
                    }
    }

    public async Task<Played> Play(Script script, CancellationToken stop)
    {
        if (!File.Exists(script.Drawing)) throw new EngineFailure("DRAWING_NOT_FOUND", $"no drawing at {script.Drawing}");
        if (!SectionList.IsSound(script.Drawing)) throw new EngineFailure("DRAWING_NOT_OPENED", $"{SectionList.Lacking(script.Drawing)}; save it to a new file and use that");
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
        string[] opened = ["/i", Openable(script.Drawing)];
        var at = Path.GetDirectoryName(Path.GetFullPath(script.Drawing))!;
        var reports = new DirectoryInfo(Path.Combine(at, "ErrorReports"));
        var reported = reports.Exists;
        int? code = null;
        try
        {
            using var console = seat.Start(script.Opened is null ? script.Lines : [seat.Wait(), .. script.Lines], script.Writes ? opened : [.. opened, "/readonly"], at);
            try
            {
                if (script.Opened is not null)
                {
                    while (!seat.Waits && !console.Process.HasExited) await Task.Delay(Pause, limit.Token);
                    if (seat.Waits) script.Opened();
                    seat.GoOn();
                }
                await console.Process.WaitForExitAsync(limit.Token);
                code = console.Process.ExitCode;
                if (code == 0) console.LetGo();
            }
            catch (Exception e)
            {
                console.Process.Kill();
                await console.Process.WaitForExitAsync(CancellationToken.None);
                if (e is not OperationCanceledException) throw;
            }
        }
        finally
        {
            await FileCopy.Released(script.Drawing);
            if (!reported) RemoveUnlessCrashed(reports);
        }
        stop.ThrowIfCancellationRequested();
        return new(code, seat.Log, Math.Round(clock.Elapsed.TotalMilliseconds, 1));
    }

    static void RemoveUnlessCrashed(DirectoryInfo reports)
    {
        try { if (reports.EnumerateFiles("*", SearchOption.AllDirectories).All(f => f.Name == "cer.log")) reports.Delete(true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    static string Short(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..8];

    static string[] Pipes(string start) => [.. Directory.GetFiles(@"\\.\pipe\", start + "*").Select(p => p[@"\\.\pipe\".Length..])];

    static int Number(string name, int otherwise) => int.TryParse(Home.Setting(name), out var n) && n > 0 ? n : otherwise;
}
