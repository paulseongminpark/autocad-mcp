using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AutocadMcp.Host;

public interface IWindow : IDisposable
{
    string? Version { get; }
    string? Drawing { get; }
    bool Idle { get; }
    TimeSpan Patience => TimeSpan.FromSeconds(30);
    void Send(string commands);
}

public static class Quiet
{
    public const string Busy = "AutoCAD is in the middle of a command; nothing was sent.";
    static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(250);

    public static async Task<bool> Settle(this IWindow window, CancellationToken stop)
    {
        for (var waited = Stopwatch.StartNew(); !window.Idle; await Task.Delay(Pause, stop))
            if (waited.Elapsed > window.Patience) return false;
        return true;
    }
}

public sealed class Window : IWindow
{
    readonly Automation autocad;

    Window(Automation autocad) => this.autocad = autocad;

    public static IWindow? Attach() => Attach("AutoCAD.Application", "AutoCAD.Application.26", "AutoCAD.Application.25.1", "AutoCAD.Application.25");

    public static IWindow? Attach(params string[] programs) => programs.Select(Automation.Running).FirstOrDefault(a => a is not null) is { } found ? new Window(found) : null;

    public string? Version => autocad.Get("Version") as string;

    public string? Drawing
    {
        get
        {
            using var document = Document();
            if (document is null) return null;
            return document.Get("FullName") is string { Length: > 0 } saved ? saved : document.Get("Name") as string;
        }
    }

    public bool Idle
    {
        get
        {
            using var state = autocad.Do("GetAcadState") as Automation;
            return state?.Get("IsQuiescent") is true;
        }
    }

    public void Send(string commands)
    {
        using var document = Document() ?? throw new COMException("AutoCAD has no active document");
        document.Do("SendCommand", commands);
    }

    Automation? Document()
    {
        try { return autocad.Get("ActiveDocument") as Automation; }
        catch (COMException) { return null; }
    }

    public void Dispose() => autocad.Dispose();
}
