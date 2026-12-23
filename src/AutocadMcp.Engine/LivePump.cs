using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Autodesk.AutoCAD.ApplicationServices.Core;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;

[assembly: CommandClass(typeof(AutocadMcp.Engine.LivePump))]

namespace AutocadMcp.Engine;

public static class LivePump
{
    const string Pump = "CADAGENT_PUMP", Look = "CADAGENT_STATUS";
    const int LongestRequest = 1 << 20;

    public static bool Serving { get; private set; }

    static string PipeName => Path.GetFileName(Environment.GetEnvironmentVariable("AUTOCAD_MCP_PUMP_PIPE")) is { Length: > 0 } name ? name : "autocad_mcp_cad_pump";
    static TimeSpan Patience => TimeSpan.FromSeconds(int.TryParse(Environment.GetEnvironmentVariable("AUTOCAD_MCP_PUMP_TIMEOUT"), out var seconds) && seconds > 0 ? seconds : 30);

    [CommandMethod(Pump, CommandFlags.Modal | CommandFlags.UsePickSet | CommandFlags.Redraw)]
    public static void Serve() => Commands.Run(Pump, _ =>
    {
        try
        {
            using var pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            Wait(pipe.WaitForConnectionAsync);
            Serving = true;
            Say($"{Pump}: client connected");
            var requests = new Requests(pipe);
            var stop = false;
            while (!stop && requests.Next() is { } line)
            {
                using var answer = new MemoryStream();
                stop = Answer(line, answer);
                Wait(limit => pipe.WriteAsync(answer.ToArray(), limit).AsTask());
            }
            Task.Run(pipe.WaitForPipeDrain).Wait(Patience);
        }
        catch (OperationCanceledException) { Say($"{Pump}: nothing came for {Patience.TotalSeconds} s"); }
        catch (AggregateException e) { throw e.GetBaseException(); }
        finally
        {
            Serving = false;
            Say($"{Pump}: stopped");
        }
    });

    [CommandMethod(Look, CommandFlags.Modal)]
    public static void Status() => Commands.Run(Look, _ => Say($"{Look}: " + JsonSerializer.Serialize(new
    {
        schema = "autocad_mcp.cad_pump_status.v1",
        command = Look,
        build_id = typeof(LivePump).Module.ModuleVersionId,
        pipe_name = @"\\.\pipe\" + PipeName,
        timeout_ms = Patience.TotalMilliseconds,
        host_mode = Ops.Live.Program,
        serving = Serving,
        start_command = Pump,
        stop_via = new { stop = true },
        supported_ops = Op.All.Where(o => !o.Declared.Writes && o.Declared.Id.StartsWith("live.")).Select(o => o.Declared.Id).Order(),
        reading_ops = Op.All.Count(o => !o.Declared.Writes),
        write_policy = "read_only"
    }, Wire.Options)));

    static bool Answer(byte[] line, Stream to)
    {
        Transaction? undone = null;
        try
        {
            return Session.Answer(Encoding.UTF8.GetString(line), to, order =>
            {
                ReadingOnly(order);
                if (!Asks(order, o => o.Needs == Needs.Window)) undone = HostApplicationServices.WorkingDatabase.TransactionManager.StartTransaction();
            });
        }
        finally { undone?.Dispose(); }
    }

    static bool Asks(Order order, Func<OpAttribute, bool> what) => order.Steps?.Any(s => Op.All.Any(o => o.Declared.Id == s.Operation && what(o.Declared))) == true;

    static void ReadingOnly(Order order)
    {
        if (order.Drawing is not null || order.SaveAs is not null || order.Steps?.Any(s => s.Answer is not null) == true)
            throw new OpError("READ_ONLY_PUMP", "the pump only reads the open drawing; send drawing, save_as and answer to AUTOCAD_MCP_SERVE");
        if (Asks(order, o => o.Writes)) throw new OpError("READ_ONLY_PUMP", "the pump only reads, and a step here changes the drawing; run it as a job on a copy");
    }

    static void Wait(Func<CancellationToken, Task> work) => Wait(async limit => { await work(limit).ConfigureAwait(false); return true; });

    static T Wait<T>(Func<CancellationToken, Task<T>> work)
    {
        using var limit = new CancellationTokenSource(Patience);
        return work(limit.Token).GetAwaiter().GetResult();
    }

    static void Say(string text) => Application.DocumentManager.MdiActiveDocument.Editor.WriteMessage($"\n{text}\n");

    sealed class Requests(Stream from)
    {
        readonly byte[] held = new byte[LongestRequest + 1];
        int count;

        public byte[]? Next()
        {
            for (var seen = 0; ;)
            {
                if (held.AsSpan(seen, count - seen).IndexOf((byte)'\n') is >= 0 and var found)
                {
                    var line = held[..(seen + found)];
                    held.AsSpan(line.Length + 1, count - line.Length - 1).CopyTo(held);
                    count -= line.Length + 1;
                    return line;
                }
                seen = count;
                if (count == held.Length) return null;
                count += Wait(limit => from.ReadAsync(held.AsMemory(count), limit).AsTask());
                if (count == seen) return null;
            }
        }
    }
}
