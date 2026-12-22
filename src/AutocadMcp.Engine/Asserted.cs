using System.Diagnostics;
using System.Text.Json;

namespace AutocadMcp.Engine;

sealed class Asserted : IDisposable
{
    sealed class Ear : TraceListener
    {
        public override void Fail(string? message, string? detail) => hearing?.said.Add(string.Join("; ", new[] { message, detail }.Where(t => !string.IsNullOrEmpty(t))));

        public override void Fail(string? message) => Fail(message, null);

        public override void Write(string? message) { }

        public override void WriteLine(string? message) { }
    }

    [ThreadStatic] static Asserted? hearing;

    readonly Asserted? outer = hearing;
    readonly List<string> said = [];

    static Asserted()
    {
        foreach (var usual in Trace.Listeners.OfType<DefaultTraceListener>()) usual.AssertUiEnabled = false;
        Trace.Listeners.Add(new Ear());
    }

    public Asserted() => hearing = this;

    public void Dispose() => hearing = outer;

    public void Tell(Utf8JsonWriter w)
    {
        if (said.Count == 0) return;
        w.WriteStartArray("warnings");
        foreach (var one in said.Distinct()) w.WriteStringValue($"AutoCAD reported an error of its own: {one}");
        w.WriteEndArray();
    }
}
