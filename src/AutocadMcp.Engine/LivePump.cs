using System.Buffers;
using System.IO.Pipelines;
using System.IO.Pipes;
using System.Text.Json;
using System.Text.Json.Nodes;
using Autodesk.AutoCAD.ApplicationServices.Core;
using Autodesk.AutoCAD.Runtime;
using PipeOptions = System.IO.Pipes.PipeOptions;

[assembly: CommandClass(typeof(AutocadMcp.Engine.LivePump))]

namespace AutocadMcp.Engine;

public static class LivePump
{
    const int LongestRequest = 1 << 20;
    static readonly JsonElement NoArguments = JsonSerializer.SerializeToElement(new { });

    public static bool Serving { get; private set; }

    static string PipeName => Path.GetFileName(Environment.GetEnvironmentVariable("AUTOCAD_MCP_PUMP_PIPE")) is { Length: > 0 } name ? name : "autocad_mcp_cad_pump";
    static TimeSpan Patience => TimeSpan.FromSeconds(int.TryParse(Environment.GetEnvironmentVariable("AUTOCAD_MCP_PUMP_TIMEOUT"), out var seconds) && seconds > 0 ? seconds : 30);
    static string Host => Path.GetFileNameWithoutExtension(Environment.ProcessPath)!.Equals("acad", StringComparison.OrdinalIgnoreCase) ? "full_autocad" : "coreconsole";

    [CommandMethod("CADAGENT_PUMP", CommandFlags.Modal | CommandFlags.UsePickSet | CommandFlags.Redraw)]
    public static void Serve()
    {
        try
        {
            using var pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            Wait(pipe.WaitForConnectionAsync);
            Serving = true;
            Say("CADAGENT_PUMP: client connected");
            var requests = PipeReader.Create(pipe);
            var stop = false;
            while (!stop && Next(requests) is { } line)
            {
                var answer = Reply(line, out stop);
                Wait(limit => pipe.WriteAsync(answer, limit).AsTask());
            }
            Task.Run(pipe.WaitForPipeDrain).Wait(Patience);
        }
        catch (OperationCanceledException) { Say($"CADAGENT_PUMP: nothing came for {Patience.TotalSeconds} s"); }
        catch (System.Exception e) when (e is IOException or AggregateException or UnauthorizedAccessException) { Say($"CADAGENT_PUMP: {e.GetBaseException().Message}"); }
        finally { Serving = false; }
        Say("CADAGENT_PUMP: stopped");
    }

    [CommandMethod("CADAGENT_STATUS", CommandFlags.Modal)]
    public static void Status() => Say("CADAGENT_STATUS: " + JsonSerializer.Serialize(new
    {
        schema = "autocad_mcp.cad_pump_status.v1",
        command = "CADAGENT_STATUS",
        build_id = typeof(LivePump).Module.ModuleVersionId,
        pipe_name = @"\\.\pipe\" + PipeName,
        timeout_ms = Patience.TotalMilliseconds,
        host_mode = Host,
        serving = Serving,
        start_command = "CADAGENT_PUMP",
        stop_via = new { stop = true },
        supported_ops = Op.All.Where(o => !o.Declared.Writes).Select(o => o.Declared.Id).Order(),
        write_policy = "read_only"
    }, Wire.Options));

    static byte[]? Next(PipeReader requests)
    {
        while (true)
        {
            var got = Wait(limit => requests.ReadAsync(limit).AsTask());
            if (got.Buffer.PositionOf((byte)'\n') is { } end)
            {
                var line = got.Buffer.Slice(0, end).ToArray();
                requests.AdvanceTo(got.Buffer.GetPosition(1, end));
                return line;
            }
            if (got.IsCompleted || got.Buffer.Length > LongestRequest) return null;
            requests.AdvanceTo(got.Buffer.Start, got.Buffer.End);
        }
    }

    static byte[] Reply(byte[] line, out bool stop)
    {
        stop = false;
        JsonObject answer;
        try
        {
            var order = JsonSerializer.Deserialize<Order>(line, Wire.Options)!;
            stop = order.Stop;
            if (order.Drawing is not null || order.SaveAs is not null || order.Answer is not null)
                throw new OpError("READ_ONLY_PUMP", "the pump only reads the open drawing; send drawing, save_as and answer to AUTOCAD_MCP_SERVE");
            var steps = (order.Steps ?? []).Select(Run).ToArray();
            answer = new() { ["steps"] = new JsonArray(steps), ["status"] = steps.All(s => (string?)s["status"] == "ok") ? "ok" : "error" };
        }
        catch (System.Exception e) { answer = Fault(e); }
        return [.. JsonSerializer.SerializeToUtf8Bytes(answer, Wire.Options), (byte)'\n'];
    }

    static JsonObject Run(Step step)
    {
        JsonObject answer;
        try
        {
            var op = Op.Find(step.Operation);
            if (op.Declared.Writes) throw new OpError("READ_ONLY_PUMP", $"{step.Operation} changes the drawing; run it as a job on a copy");
            var db = Application.DocumentManager.MdiActiveDocument.Database;
            using var tr = db.TransactionManager.StartTransaction();
            answer = new() { ["result"] = Node(op.Run(new Job(db, tr, Host), step.Args.ValueKind == JsonValueKind.Undefined ? NoArguments : step.Args)), ["status"] = "ok" };
        }
        catch (System.Exception e) { answer = Fault(e); }
        answer.Insert(0, "operation", step.Operation);
        return answer;
    }

    static JsonNode? Node(object? result)
    {
        if (result is not Action<Utf8JsonWriter> stream) return JsonSerializer.SerializeToNode(result, Wire.Options);
        using var text = new MemoryStream();
        using (var w = Wire.Writer(text)) stream(w);
        return JsonNode.Parse(text.ToArray());
    }

    static JsonObject Fault(System.Exception e) => new()
    {
        ["result"] = Node((e as OpError)?.Result),
        ["status"] = "error",
        ["error_code"] = e switch { OpError o => o.Code, Autodesk.AutoCAD.Runtime.Exception a => a.ErrorStatus.ToString(), _ => e.GetType().Name },
        ["error"] = e.Message
    };

    static void Wait(Func<CancellationToken, Task> work) => Wait(async limit => { await work(limit).ConfigureAwait(false); return true; });

    static T Wait<T>(Func<CancellationToken, Task<T>> work)
    {
        using var limit = new CancellationTokenSource(Patience);
        return work(limit.Token).GetAwaiter().GetResult();
    }

    static void Say(string text) => Application.DocumentManager.MdiActiveDocument.Editor.WriteMessage($"\n{text}\n");
}
