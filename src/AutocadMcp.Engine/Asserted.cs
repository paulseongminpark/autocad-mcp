using System.Diagnostics;
using System.Text.Json;

namespace AutocadMcp.Engine;

sealed class Asserted : TraceListener
{
    readonly TraceListener[] usual = [.. Trace.Listeners.Cast<TraceListener>()];
    readonly List<string> said = [];

    public Asserted()
    {
        Trace.Listeners.Clear();
        Trace.Listeners.Add(this);
    }

    public void Tell(Utf8JsonWriter w)
    {
        if (said.Count == 0) return;
        w.WriteStartArray("warnings");
        foreach (var one in said.Distinct()) w.WriteStringValue($"AutoCAD reported an error of its own: {one}");
        w.WriteEndArray();
    }

    public override void Fail(string? message, string? detail) => said.Add(string.Join("; ", new[] { message, detail }.Where(t => !string.IsNullOrEmpty(t))));

    public override void Fail(string? message) => Fail(message, null);

    public override void Write(string? message) { }

    public override void WriteLine(string? message) { }

    protected override void Dispose(bool disposing)
    {
        Trace.Listeners.Clear();
        Trace.Listeners.AddRange(usual);
        base.Dispose(disposing);
    }
}
