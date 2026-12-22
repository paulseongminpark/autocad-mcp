using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace AutocadMcp.Compare;

sealed unsafe partial class Dialogs(int process)
{
    const string DialogClass = "#32770";
    const uint CloseWindow = 0x10, PressButton = 0x111;
    const int IgnoreButton = 5;
    static readonly TimeSpan Shown = TimeSpan.FromSeconds(1);

    Dictionary<nint, long> open = [];

    public List<string> Closed { get; } = [];

    public void CloseThoseShown()
    {
        var now = Stopwatch.GetTimestamp();
        open = Listed(0).Where(w => IsWindowVisible(w) != 0 && Owns(w) && Told(&GetClassNameW, w) == DialogClass).ToDictionary(w => w, w => open.GetValueOrDefault(w, now));
        foreach (var (dialog, since) in open.ToArray())
        {
            if (Stopwatch.GetElapsedTime(since, now) < Shown) continue;
            Closed.Add(string.Join(" | ", Listed(dialog).Prepend(dialog).Select(w => Told(&GetWindowTextW, w)).Where(text => text.Length > 0)));
            open[dialog] = now;
            if (GetDlgItem(dialog, IgnoreButton) != 0) PostMessageW(dialog, PressButton, IgnoreButton, 0);
            else PostMessageW(dialog, CloseWindow, 0, 0);
        }
    }

    bool Owns(nint window)
    {
        int owner;
        GetWindowThreadProcessId(window, &owner);
        return owner == process;
    }

    static List<nint> Listed(nint parent)
    {
        List<nint> found = [];
        var held = GCHandle.Alloc(found);
        try { EnumChildWindows(parent, &Add, GCHandle.ToIntPtr(held)); }
        finally { held.Free(); }
        return found;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int Add(nint window, nint list)
    {
        ((List<nint>)GCHandle.FromIntPtr(list).Target!).Add(window);
        return 1;
    }

    static string Told(delegate*<nint, char*, int, int> ask, nint window)
    {
        const int Longest = 400;
        var text = stackalloc char[Longest];
        return new(text, 0, ask(window, text, Longest));
    }

    [LibraryImport("user32")] private static partial int EnumChildWindows(nint parent, delegate* unmanaged[Stdcall]<nint, nint, int> each, nint list);
    [LibraryImport("user32")] private static partial int IsWindowVisible(nint window);
    [LibraryImport("user32")] private static partial int GetWindowThreadProcessId(nint window, int* process);
    [LibraryImport("user32")] private static partial int GetClassNameW(nint window, char* text, int longest);
    [LibraryImport("user32")] private static partial int GetWindowTextW(nint window, char* text, int longest);
    [LibraryImport("user32")] private static partial nint GetDlgItem(nint dialog, int button);
    [LibraryImport("user32")] private static partial int PostMessageW(nint window, uint message, nint which, nint detail);
}
