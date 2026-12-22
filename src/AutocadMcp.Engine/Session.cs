using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Autodesk.AutoCAD.ApplicationServices.Core;
using Autodesk.AutoCAD.DatabaseServices;

namespace AutocadMcp.Engine;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record Step(string Operation, JsonElement Args = default);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record Order(string? Drawing = null, Step[]? Steps = null, string? SaveAs = null, string? Answer = null, bool Stop = false);

public static class Session
{
    public const string ResultSchema = "autocad_mcp.native_job_result.v1";

    public static bool Single(string input, string output, Database db)
    {
        using var file = File.Create(output);
        return Reply(file, w =>
        {
            using var request = JsonDocument.Parse(File.ReadAllBytes(input));
            w.WriteString("schema", ResultSchema);
            w.WriteString("engine", "autocad_dotnet");
            return Run(new Step(request.RootElement.GetProperty("operation").GetString()!, request.RootElement), db, w);
        });
    }

    public static void Serve(string name, TimeSpan idle)
    {
        var pipe = Listen(name);
        try
        {
            while (true)
            {
                using var limit = new CancellationTokenSource(idle);
                try
                {
                    pipe.WaitForConnectionAsync(limit.Token).GetAwaiter().GetResult();
                    using var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 1 << 16, true);
                    while (reader.ReadLine() is { } line)
                        if (Answer(line, pipe)) return;
                }
                catch (OperationCanceledException) { return; }
                catch (IOException) { }
                var next = Listen(name);
                pipe.Dispose();
                pipe = next;
            }
        }
        finally { pipe.Dispose(); }
    }

    static NamedPipeServerStream Listen(string name) =>
        new(name, PipeDirection.InOut, 2, PipeTransmissionMode.Byte, PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous);

    public static bool Answer(string line, Stream to, Action<Order>? admit = null)
    {
        using var answer = new MemoryStream();
        var stop = false;
        Reply(answer, w =>
        {
            var order = JsonSerializer.Deserialize<Order>(line, Wire.Options)!;
            admit?.Invoke(order);
            stop = order.Stop;
            if (stop) return Close(w, true);
            if (order.Answer is null) return Run(order, w);
            using var file = File.Create(order.Answer);
            var ok = Reply(file, x => Run(order, x));
            w.WriteString("answer", order.Answer);
            return Close(w, ok);
        });
        answer.WriteByte((byte)'\n');
        answer.WriteTo(to);
        return stop;
    }

    static bool Reply(Stream to, Func<Utf8JsonWriter, bool> body)
    {
        try { return Write(body); }
        catch (System.Exception e)
        {
            to.SetLength(0);
            return Write(w => Fault(w, e));
        }

        bool Write(Func<Utf8JsonWriter, bool> content)
        {
            using var w = Wire.Writer(to);
            w.WriteStartObject();
            var ok = content(w);
            w.WriteEndObject();
            return ok;
        }
    }

    static bool Run(Order order, Utf8JsonWriter w)
    {
        var clock = Stopwatch.StartNew();
        var before = HostApplicationServices.WorkingDatabase;
        using var side = order.Drawing is null ? null : Drawing.Open(order.Drawing);
        var db = side ?? before;
        HostApplicationServices.WorkingDatabase = db;
        try
        {
            var opened = clock.Elapsed.TotalMilliseconds;
            var ok = true;
            w.WriteStartArray("steps");
            foreach (var step in order.Steps ?? [])
            {
                w.WriteStartObject();
                ok &= Run(step, db, w);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            var ran = clock.Elapsed.TotalMilliseconds;
            if (order.SaveAs is not null && ok)
            {
                if (side is not null) Followers.EvaluateFields(side);
                w.WritePropertyName("saved");
                JsonSerializer.Serialize(w, Drawing.Save(db, order.SaveAs), Wire.Options);
            }
            w.WriteNumber("open_ms", Math.Round(opened, 1));
            w.WriteNumber("run_ms", Math.Round(ran - opened, 1));
            w.WriteNumber("save_ms", Math.Round(clock.Elapsed.TotalMilliseconds - ran, 1));
            return Close(w, ok);
        }
        finally { HostApplicationServices.WorkingDatabase = before; }
    }

    static bool Run(Step step, Database db, Utf8JsonWriter w)
    {
        w.WriteString("operation", step.Operation);
        try
        {
            var op = Op.Find(step.Operation);
            var host = Host(db);
            op.Admit(host);
            using var followers = op.Declared.Writes && host == "side_database" ? new Followers(db) : null;
            using (var tr = db.TransactionManager.StartTransaction())
            {
                Result(w, op.Run(new Job(db, tr, host), step.Args));
                tr.Commit();
            }
            followers?.Update();
            return Close(w, true);
        }
        catch (Broken) { throw; }
        catch (System.Exception e)
        {
            Result(w, (e as OpError)?.Result);
            return Fault(w, e);
        }
    }

    static void Result(Utf8JsonWriter w, object? result)
    {
        if (result is null) return;
        if (result is Action<Utf8JsonWriter> stream)
        {
            w.WritePropertyName("result");
            try { stream(w); } catch (System.Exception e) { throw new Broken(e); }
            return;
        }
        var text = JsonSerializer.SerializeToUtf8Bytes(result, result.GetType(), Wire.Options);
        w.WritePropertyName("result");
        w.WriteRawValue(text, true);
    }

    static string Host(Database db) =>
        Application.DocumentManager.MdiActiveDocument?.Database != db ? "side_database"
        : Path.GetFileNameWithoutExtension(Environment.ProcessPath) is { } name && name.Equals("acad", StringComparison.OrdinalIgnoreCase) ? "full_autocad" : "coreconsole";

    static bool Close(Utf8JsonWriter w, bool ok)
    {
        w.WriteString("status", ok ? "ok" : "error");
        return ok;
    }

    static bool Fault(Utf8JsonWriter w, System.Exception e)
    {
        var cause = e is Broken ? e.InnerException! : e;
        w.WriteString("status", "error");
        w.WriteString("error_code", cause switch { OpError o => o.Code, Autodesk.AutoCAD.Runtime.Exception a => a.ErrorStatus.ToString(), _ => cause.GetType().Name });
        w.WriteString("error", cause.Message);
        return false;
    }

    sealed class Broken(System.Exception cause) : System.Exception(cause.Message, cause);
}
