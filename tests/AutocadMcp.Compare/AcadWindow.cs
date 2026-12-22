using System.Diagnostics;
using System.Runtime.InteropServices;
using AutocadMcp.Host;

namespace AutocadMcp.Compare;

sealed class AcadWindow : IAsyncDisposable
{
    static readonly TimeSpan Look = TimeSpan.FromMilliseconds(250), Beat = TimeSpan.FromMilliseconds(50), Dying = TimeSpan.FromSeconds(3), StartLimit = TimeSpan.FromMinutes(3), Goodbye = TimeSpan.FromMinutes(1);
    static readonly HashSet<int> started = [];

    readonly Settings settings;
    readonly Process process;
    readonly Dialogs dialogs;
    Automation? autocad;
    IWindow? window;

    AcadWindow(Installation at, string work, string support)
    {
        settings = new(at.Release, Path.GetFullPath(support));
        var start = new ProcessStartInfo(Path.Combine(at.Folder, "acad.exe"), ["/product", "ACAD", "/language", settings.Language, "/nologo", "/p", Settings.Profile]) { WorkingDirectory = work, RedirectStandardOutput = true };
        start.Environment["WEBVIEW2_USER_DATA_FOLDER"] = $"{work}/webview";
        process = Process.Start(start)!;
        started.Add(process.Id);
        process.BeginOutputReadLine();
        dialogs = new(process.Id);
    }

    public IReadOnlyList<string> ClosedDialogs => dialogs.Closed;

    public static async Task<AcadWindow> Open(Installation at, string work, string support, string drawing, IEnumerable<string> commands)
    {
        for (var told = 0; Others().FirstOrDefault() is { Id: var other }; told = other, await Task.Delay(TimeSpan.FromSeconds(5)))
            if (told != other) Console.WriteLine($"AutoCAD {other} was not started by this tool; waiting until it is closed");
        if (Directory.Exists(support)) Directory.Delete(support, true);
        var opened = new AcadWindow(at, work, support);
        var failure = await opened.Through(() =>
        {
            opened.Attach(at.Release);
            opened.settings.GiveBackProfile();
            opened.Send(drawing, commands);
        }, StartLimit);
        if (failure is null) return opened;
        await opened.DisposeAsync();
        throw new InvalidOperationException($"the AutoCAD window did not open: {failure}");
    }

    public async Task<string?> Run(string drawing, IEnumerable<string> commands, TimeSpan limit)
    {
        dialogs.Closed.Clear();
        return await Through(() =>
        {
            Send(drawing, commands);
            CloseDrawings(1);
        }, limit);
    }

    void Attach(Version release)
    {
        string[] programs = [$"AutoCAD.Application.{release.ToString(2)}", $"AutoCAD.Application.{release.Major}"];
        for (; !process.HasExited; Thread.Sleep(Look))
            try
            {
                autocad = programs.Select(Automation.Running).FirstOrDefault(found => found is not null);
                if (autocad is null || ProfileOf(autocad) != Settings.Profile) continue;
                window = Window.Attach(programs)!;
                Settle();
                return;
            }
            catch (COMException) { }
    }

    static string? ProfileOf(Automation autocad)
    {
        using var preferences = (Automation)autocad.Get("Preferences")!;
        using var profiles = (Automation)preferences.Get("Profiles")!;
        return profiles.Get("ActiveProfile") as string;
    }

    void Send(string drawing, IEnumerable<string> commands)
    {
        using (var drawings = (Automation)autocad!.Get("Documents")!) (drawings.Do("Open", drawing, "True") as Automation)?.Dispose();
        Settle();
        window!.Send(string.Join('\n', [.. commands, ""]));
        Settle();
    }

    void CloseDrawings(int left)
    {
        using var drawings = (Automation)autocad!.Get("Documents")!;
        while (drawings.Get("Count") is int count && count > left)
        {
            using var drawing = (Automation)autocad.Get("ActiveDocument")!;
            drawing.Do("Close", "False");
        }
    }

    void Settle()
    {
        while (!window!.Idle) Thread.Sleep(Beat);
    }

    async Task<string?> Through(Action work, TimeSpan limit)
    {
        var (doing, waited) = (Task.Run(work), Stopwatch.StartNew());
        for (; !doing.IsCompleted; await Task.WhenAny(doing, Task.Delay(Look)))
        {
            settings.ChangedByOthers |= Others().Any(other => other.MainWindowHandle != 0);
            dialogs.CloseThoseShown();
            if (process.HasExited) return Ended;
            if (waited.Elapsed <= limit) continue;
            process.Kill();
            return $"no end after {limit.TotalSeconds:0} s";
        }
        return !doing.IsFaulted ? null : process.WaitForExit(Dying) ? Ended : doing.Exception.GetBaseException().Message;
    }

    string Ended => $"AutoCAD ended with {process.ExitCode:X8}";

    static IEnumerable<Process> Others() => Process.GetProcessesByName("acad").Where(acad => !started.Contains(acad.Id));

    public async ValueTask DisposeAsync()
    {
        await Through(() =>
        {
            CloseDrawings(0);
            autocad!.Do("Quit");
            process.WaitForExit();
        }, Goodbye);
        if (!process.HasExited) process.Kill();
        await process.WaitForExitAsync();
        window?.Dispose();
        autocad?.Dispose();
        settings.Dispose();
        process.Dispose();
    }
}
