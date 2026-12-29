using System.Diagnostics;
using System.IO.Pipes;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Autodesk.AutoCAD.ApplicationServices.Core;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Microsoft.Win32.SafeHandles;

namespace AutocadMcp.Engine;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record Step(string Operation, JsonElement Args = default, string? Answer = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record Order(string? Drawing = null, Step[]? Steps = null, string? SaveAs = null, string? Draft = null, string? Opened = null, bool Stop = false, bool CarryOn = false, double? Seconds = null);

public static class Session
{
    const long Enough = 2L << 30;
    const string ResultSchema = "autocad_mcp.autocad_native_job_result.v1", Native = "native_objectarx";
    static readonly string Build = typeof(Session).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;

    public static bool Single(string input, string output, Database db) => Filed(output, db, () =>
    {
        var request = JsonElement.Parse(File.ReadAllBytes(input));
        return new Step(request.GetProperty("operation").GetString()!, request);
    }, new()) is null;

    public static void Serve(string name, TimeSpan idle)
    {
        var pipe = Listen(name);
        Deadline.EndTheProcessWhenPassed(() => IsConnected(pipe));
        Deadline.EndTheProcessWhenAutocadGivesUp();
        Application.DocumentManager.MdiActiveDocument.Editor.WriteMessage("\nAUTOCAD_MCP_SERVE: ready\n");
        try
        {
            while (true)
            {
                var connecting = pipe.WaitForConnectionAsync();
                if (Task.WaitAny([connecting], idle) < 0 && !IsConnected(pipe)) return;
                try
                {
                    connecting.GetAwaiter().GetResult();
                    using var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 1 << 16, true);
                    while (reader.ReadLine() is { } line)
                        if (Answer(line, pipe)) return;
                    if (Environment.WorkingSet > Enough) return;
                }
                catch (IOException) { }
                var next = Listen(name);
                pipe.Dispose();
                pipe = next;
            }
        }
        finally { pipe.Dispose(); }
    }

    static bool IsConnected(NamedPipeServerStream pipe)
    {
        try { return PeekNamedPipe(pipe.SafePipeHandle, 0, 0, 0, 0, 0); }
        catch (ObjectDisposedException) { return true; }
    }

    [DllImport("kernel32")] static extern bool PeekNamedPipe(SafePipeHandle pipe, nint to, int room, nint read, nint waiting, nint left);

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
            using var until = Deadline.Within(order.Seconds is { } given ? TimeSpan.FromSeconds(given) : TimeSpan.MaxValue);
            if (!stop) return Run(order, w, () => to.WriteByte((byte)' '));
            w.WriteString("status", "ok");
            return null;
        });
        answer.WriteByte((byte)'\n');
        answer.WriteTo(to);
        return stop;
    }

    static System.Exception? Reply(Stream to, Func<Utf8JsonWriter, System.Exception?> body)
    {
        try { return Write(body); }
        catch (System.Exception e)
        {
            to.SetLength(0);
            return Write(w => Fault(w, e));
        }

        System.Exception? Write(Func<Utf8JsonWriter, System.Exception?> content)
        {
            using var w = Wire.Writer(to);
            w.WriteStartObject();
            w.WriteString("build", Build);
            var failure = content(w);
            w.WriteEndObject();
            return failure;
        }
    }

    static System.Exception? Run(Order order, Utf8JsonWriter w, Action stillWanted)
    {
        var clock = Stopwatch.StartNew();
        if (order.Opened is not null && Application.GetSystemVariable("DWGTITLED") is (short)0) throw new OpError("DRAWING_NOT_OPENED", $"AutoCAD did not open {order.Opened}");
        var (before, tolerance) = (HostApplicationServices.WorkingDatabase, Tolerance.Global);
        using var original = Drawing.Hold(order.Drawing ?? before.OriginalFileName);
        using var side = order.Drawing is null ? null : Drawing.Open(order.Drawing);
        var db = side ?? before;
        using var origin = order.Opened is { } copied ? Drawing.Rejoin(before, copied) : null;
        if (Drawing.IsDxf(order.Opened)) Drawing.Apart(ObjectModules.Load);
        HostApplicationServices.WorkingDatabase = db;
        try
        {
            var trail = new Trail { Alone = order.Steps is [_], OnlyReads = order.SaveAs is null && (order.Steps ?? []).All(step => Op.OnlyReads(step.Operation)) };
            ArchitecturalObjects.AreDrawn = side is null && trail.OnlyReads && !Screen.Here;
            if (side is not null)
            {
                if (trail.OnlyReads) ArchitecturalObjects.GetReady(side);
                MissingFonts.AlignTextsAsAutocadDoesOnOpening(side);
            }
            var opened = clock.Elapsed.TotalMilliseconds;
            System.Exception? failure = null;
            var done = 0;
            using var followers = new Followers(db, side is not null);
            w.WriteStartArray("steps");
            foreach (var step in order.Steps ?? [])
            {
                w.WriteStartObject();
                var fault = step.Answer is null ? Run(step, db, w, trail, followers) : Filed(step, db, w, trail, followers);
                w.WriteEndObject();
                if (fault is null && step.Answer is null) done++;
                failure = fault ?? failure;
                if (fault is not null && order.SaveAs is not null && !order.CarryOn) break;
            }
            w.WriteEndArray();
            var ran = clock.Elapsed.TotalMilliseconds;
            var saves = order.SaveAs is not null && (failure is null || order.CarryOn && done > 0);
            if (saves)
            {
                using var warnings = new Warnings();
                trail.Promises.Update(() =>
                {
                    followers.Update();
                    Fields.EvaluateOwn(db);
                });
                w.WritePropertyName("saved");
                JsonSerializer.Serialize(w, Drawing.Save(db, order.SaveAs!, order.Draft, trail.Promises.Keep(), stillWanted), Wire.Options);
                warnings.Tell(w);
            }
            if ((saves || order.SaveAs is null) && followers.Untied is { Length: > 0 } untied)
            {
                w.WritePropertyName("associations_lost");
                JsonSerializer.Serialize(w, untied, Wire.Options);
            }
            w.WriteNumber("open_ms", Math.Round(opened, 1));
            w.WriteNumber("run_ms", Math.Round(ran - opened, 1));
            w.WriteNumber("save_ms", Math.Round(clock.Elapsed.TotalMilliseconds - ran, 1));
            w.WriteString("status", failure is null ? "ok" : "error");
            return failure;
        }
        finally { (HostApplicationServices.WorkingDatabase, Tolerance.Global) = (before, tolerance); }
    }

    static System.Exception? Filed(Step step, Database db, Utf8JsonWriter w, Trail trail, Followers followers)
    {
        using var warnings = new Warnings();
        var failure = Filed(step.Answer!, db, () => step, trail, followers);
        w.WriteString("operation", step.Operation);
        w.WriteString("answer", step.Answer);
        w.WriteNumber("bytes", new FileInfo(step.Answer!).Length);
        warnings.Tell(w);
        if (failure is not null) return Fault(w, failure);
        w.WriteString("status", "ok");
        return null;
    }

    static System.Exception? Filed(string output, Database db, Func<Step> step, Trail trail, Followers? followers = null)
    {
        using var file = File.Create(output);
        return Reply(file, w =>
        {
            var asked = step();
            w.WriteString("schema", ResultSchema);
            w.WriteString("engine", Native);
            return Run(asked, db, w, trail, followers);
        });
    }

    static System.Exception? Run(Step step, Database db, Utf8JsonWriter w, Trail trail, Followers? followers)
    {
        w.WriteString("operation", step.Operation);
        using var warnings = new Warnings();
        byte[]? result = null;
        try
        {
            var op = Op.Find(step.Operation);
            var host = Host(db);
            op.Admit(host);
            var (args, ignored) = op.Given(trail.Fill(step.Args));
            if (ignored.Length > 0)
            {
                w.WritePropertyName("ignored");
                JsonSerializer.Serialize(w, ignored, Wire.Options);
            }
            if (followers is not null && (!op.Declared.Writes || op.Declared.Settles)) trail.Promises.Update(followers.Update);
            var erasures = followers?.Erasures;
            using (var tr = db.TransactionManager.StartTransaction())
            {
                try { result = Result(w, op.Run(new Job(db, tr, host) { Followers = followers, Alone = trail.Alone, OnlyReads = trail.OnlyReads, Promises = trail.Promises }, args)); }
                catch
                {
                    if (followers is null || followers.Erasures != erasures) Commands.Finish(followers);
                    throw;
                }
                trail.Promises.Commit(tr.Commit);
                if (followers is not null) trail.Promises.Release(followers.Stirred);
            }
            warnings.Tell(w);
            w.WriteString("status", "ok");
            return null;
        }
        catch (Broken) { throw; }
        catch (System.Exception e)
        {
            result = Result(w, (e as OpError)?.Result);
            warnings.Tell(w);
            return Fault(w, e);
        }
        finally { trail.Add(step.Answer is null ? result : null); }
    }

    static byte[]? Result(Utf8JsonWriter w, object? result)
    {
        if (result is null) return null;
        if (result is Action<Utf8JsonWriter> stream)
        {
            w.WritePropertyName("result");
            try { stream(w); } catch (System.Exception e) { throw new Broken(e); }
            return null;
        }
        var text = JsonSerializer.SerializeToUtf8Bytes(result, result.GetType(), Wire.Options);
        w.WritePropertyName("result");
        w.WriteRawValue(text, true);
        return text;
    }

    static string Host(Database db) =>
        Drawing.IsAside(db) ? "side_database"
        : Screen.Here ? "full_autocad" : "coreconsole";

    static System.Exception Fault(Utf8JsonWriter w, System.Exception e)
    {
        var cause = e is Broken ? e.InnerException! : e;
        if (cause is TypeInitializationException) cause = cause.GetBaseException();
        w.WriteString("status", "error");
        w.WriteString("error_code", cause switch { OpError o => o.Code, Autodesk.AutoCAD.Runtime.Exception a => a.ErrorStatus.ToString(), _ => cause.GetType().Name });
        w.WriteString("error", cause.Message);
        return e;
    }

    sealed class Broken(System.Exception cause) : System.Exception(cause.Message, cause);
}
