using System.Runtime.InteropServices;

namespace AutocadMcp.Host;

public interface IWindow : IDisposable
{
    string? Version { get; }
    string? Drawing { get; }
    bool Idle { get; }
    void Send(string commands);
}

public sealed class Window : IWindow
{
    readonly Automation autocad;

    Window(Automation autocad) => this.autocad = autocad;

    public static IWindow? Attach() => Attach("AutoCAD.Application", "AutoCAD.Application.26");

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
