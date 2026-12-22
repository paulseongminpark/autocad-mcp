using System.Diagnostics;
using System.Text;
using System.Text.Json;
using AutocadMcp.Engine;

namespace AutocadMcp.Tests;

public sealed class AssertedTests
{
    static string Told(Asserted asserted)
    {
        using var to = new MemoryStream();
        using (var w = new Utf8JsonWriter(to, new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            w.WriteStartObject();
            asserted.Tell(w);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(to.ToArray());
    }

    [Fact]
    public void What_autocad_complains_about_during_an_operation_becomes_a_warning()
    {
        using var asserted = new Asserted();
        var ear = Trace.Listeners.Cast<TraceListener>().Single(l => l.GetType().DeclaringType == typeof(Asserted));
        ear.Fail("넓이가 0이다", "Pane");
        ear.Fail("넓이가 0이다", "Pane");
        Assert.Equal("""{"warnings":["AutoCAD reported an error of its own: 넓이가 0이다; Pane"]}""", Told(asserted));
    }

    [Fact]
    public async Task Another_thread_can_write_a_trace_line_while_operations_run()
    {
        using var done = new CancellationTokenSource();
        var writer = Task.Run(() => { while (!done.IsCancellationRequested) Trace.WriteLine("Forgot to call Dispose?"); }, TestContext.Current.CancellationToken);
        for (var clock = Stopwatch.StartNew(); clock.ElapsedMilliseconds < 300 && !writer.IsCompleted;)
            using (var asserted = new Asserted()) Assert.Equal("{}", Told(asserted));
        done.Cancel();
        await writer;
    }
}
