using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;
using AutocadMcp.Ir;

namespace AutocadMcp.Host;

sealed class Line(NamedPipeClientStream pipe, string name) : IDisposable
{
    const int StackOverflow = unchecked((int)0xC00000FD);
    static readonly TimeSpan Grace = TimeSpan.FromSeconds(30);

    public string Name => name;
    public bool RanOutOfStack { get; private set; }

    public static async Task<Line?> Open(string name, CancellationToken stop)
    {
        var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            await pipe.ConnectAsync(0, stop);
            return new(pipe, name);
        }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException) { pipe.Dispose(); }
        catch { pipe.Dispose(); throw; }
        return null;
    }

    public async Task<Answer> Ask(Order order, CancellationToken stop)
    {
        var clock = Stopwatch.StartNew();
        using var process = Launch.Behind(pipe.SafePipeHandle);
        var (id, console) = (process?.Id ?? 0, IsConsole(process));
        using var kill = stop.Register(() => { if (console) process!.Kill(); });
        try
        {
            var body = await Send(new JsonObject
            {
                ["drawing"] = order.AsDocument ? null : Full(order.Drawing),
                ["steps"] = new JsonArray([.. order.Steps.Select(s => new JsonObject { ["operation"] = s.Operation, ["args"] = s.Args?.DeepClone() ?? new JsonObject(), ["answer"] = Full(s.Answer) })]),
                ["save_as"] = Full(order.SaveAs), ["draft"] = order.Draft, ["carry_on"] = order.CarryOn, ["opened"] = order.AsDocument ? Full(order.Drawing) : null,
                ["seconds"] = (order.Limit + Grace).TotalSeconds
            }, stop);
            if (order.AsDocument) await Retire(stop);
            return new(body, name, Math.Round(clock.Elapsed.TotalMilliseconds, 1)) { Process = id };
        }
        catch (IOException) when (console)
        {
            process!.Kill();
            await process.WaitForExitAsync(stop);
            RanOutOfStack = process.ExitCode == StackOverflow;
            throw;
        }
    }

    static string? Full(string? path) => path is null ? null : Path.GetFullPath(path);

    public async Task Retire(CancellationToken stop)
    {
        try { await Send(new JsonObject { ["stop"] = true }, stop); }
        catch (IOException) { }
    }

    async Task<JsonObject> Send(JsonObject request, CancellationToken stop)
    {
        await pipe.WriteAsync(Encoding.UTF8.GetBytes(request.ToJsonString(Json.Tight) + "\n"), stop);
        using var reply = new MemoryStream();
        var part = new byte[1 << 16];
        do
        {
            var got = await pipe.ReadAsync(part, stop);
            if (got == 0) throw new EndOfStreamException("the AutoCAD console ended before it answered");
            reply.Write(part, 0, got);
        }
        while (reply.GetBuffer()[reply.Length - 1] != '\n');
        reply.Position = 0;
        return JsonNode.Parse(reply)!.AsObject();
    }

    static bool IsConsole(Process? process)
    {
        try { return process?.ProcessName.Equals("accoreconsole", StringComparison.OrdinalIgnoreCase) == true && !process.SafeHandle.IsInvalid; }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception) { return false; }
    }

    public void Dispose() => pipe.Dispose();
}
