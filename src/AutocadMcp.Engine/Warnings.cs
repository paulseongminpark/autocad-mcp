using System.Diagnostics;
using System.Text.Json;

namespace AutocadMcp.Engine;

sealed class Warnings : IDisposable
{
    sealed class Ear : TraceListener
    {
        public override void Fail(string? message, string? detail) => Add($"AutoCAD reported an error of its own: {string.Join("; ", new[] { message, detail }.Where(t => !string.IsNullOrEmpty(t)))}");

        public override void Fail(string? message) => Fail(message, null);

        public override void Write(string? message) { }

        public override void WriteLine(string? message) { }
    }

    [ThreadStatic] static Warnings? current;

    readonly Warnings? outer = current;
    readonly List<string> said = [];

    static Warnings()
    {
        foreach (var usual in Trace.Listeners.OfType<DefaultTraceListener>()) usual.AssertUiEnabled = false;
        Trace.Listeners.Add(new Ear());
    }

    public Warnings() => current = this;

    public void Dispose()
    {
        outer?.said.AddRange(said);
        current = outer;
    }

    public static void Add(string warning) => current?.said.Add(warning);

    public void Tell(Utf8JsonWriter w)
    {
        if (said.Count == 0) return;
        w.WriteStartArray("warnings");
        foreach (var one in said.Distinct()) w.WriteStringValue(one);
        w.WriteEndArray();
    }
}
