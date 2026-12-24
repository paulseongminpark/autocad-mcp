using System.Diagnostics;
using System.Text;
using System.Text.Json;
using AutocadMcp.Engine;

namespace AutocadMcp.Tests;

public sealed class WarningsTests
{
    static string Told(Warnings warnings)
    {
        using var to = new MemoryStream();
        using (var w = new Utf8JsonWriter(to, new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            w.WriteStartObject();
            warnings.Tell(w);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(to.ToArray());
    }

    [Fact]
    public void What_autocad_complains_about_during_an_operation_becomes_a_warning()
    {
        using var warnings = new Warnings();
        var ear = Trace.Listeners.Cast<TraceListener>().Single(l => l.GetType().DeclaringType == typeof(Warnings));
        ear.Fail("넓이가 0이다", "Pane");
        ear.Fail("넓이가 0이다", "Pane");
        Assert.Equal("""{"warnings":["AutoCAD reported an error of its own: 넓이가 0이다; Pane"]}""", Told(warnings));
    }

    [Fact]
    public void An_operation_adds_its_own_warning_to_the_step_that_runs()
    {
        using var step = new Warnings();
        using (var inner = new Warnings())
        {
            Warnings.Add("선종류 'NOLT'가 없다");
            Assert.Equal("""{"warnings":["선종류 'NOLT'가 없다"]}""", Told(inner));
        }
        Assert.Equal("""{"warnings":["선종류 'NOLT'가 없다"]}""", Told(step));
    }

    [Fact]
    public async Task Another_thread_can_write_a_trace_line_while_operations_run()
    {
        using var done = new CancellationTokenSource();
        var writer = Task.Run(() => { while (!done.IsCancellationRequested) Trace.WriteLine("Forgot to call Dispose?"); }, TestContext.Current.CancellationToken);
        for (var clock = Stopwatch.StartNew(); clock.ElapsedMilliseconds < 300 && !writer.IsCompleted;)
            using (var warnings = new Warnings()) Assert.Equal("{}", Told(warnings));
        done.Cancel();
        await writer;
    }
}
