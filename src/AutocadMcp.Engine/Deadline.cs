using System.Reflection;
using System.Runtime.InteropServices;

namespace AutocadMcp.Engine;

static class Deadline
{
    const uint Passed = 1, GaveUp = 0xE0000002, StackOverflow = 0xC00000FD;
    const int Committed = 0x1000, Guarded = 0x100;
    const nint ThisProcess = -1;
    static readonly TimeSpan Look = TimeSpan.FromMilliseconds(500), Alone = TimeSpan.FromSeconds(5);
    static long due = long.MaxValue;
    static bool saving;

    public static IDisposable Within(TimeSpan time)
    {
        var before = Volatile.Read(ref due);
        Volatile.Write(ref due, Math.Min(before, After(time)));
        return new Undo(() => Volatile.Write(ref due, before));
    }

    public static IDisposable NotWhileSaving()
    {
        Volatile.Write(ref saving, true);
        return new Undo(() => Volatile.Write(ref saving, false));
    }

    sealed class Undo(Action act) : IDisposable
    {
        public void Dispose() => act();
    }

    public static void EndTheProcessWhenPassed(Func<bool> isWaitedFor)
    {
        GetCurrentThreadStackLimits(out var stack, out _);
        foreach (var needsNoHeap in (string[])[nameof(VirtualQuery), nameof(TerminateProcess)])
            Marshal.Prelink(typeof(Deadline).GetMethod(needsNoHeap, BindingFlags.NonPublic | BindingFlags.Static)!);
        new Thread(() =>
        {
            for (var left = long.MaxValue; ; Thread.Sleep(Look))
            {
                if (IsInUse(stack + Environment.SystemPageSize)) TerminateProcess(ThisProcess, StackOverflow);
                var end = Volatile.Read(ref due);
                left = end == long.MaxValue || Volatile.Read(ref saving) || isWaitedFor() ? long.MaxValue : Math.Min(left, After(Alone));
                if (Environment.TickCount64 >= Math.Min(end, left)) TerminateProcess(ThisProcess, Passed);
            }
        }) { IsBackground = true }.Start();
    }

    public static void EndTheProcessWhenAutocadGivesUp() =>
        AppDomain.CurrentDomain.FirstChanceException += (_, thrown) => { if (thrown.Exception is SEHException) TerminateProcess(ThisProcess, GaveUp); };

    static bool IsInUse(nint page) => VirtualQuery(page, out var memory, Marshal.SizeOf<Memory>()) != 0 && memory.State == Committed && (memory.Protection & Guarded) == 0;

    struct Memory
    {
        public nint Start, Reserved, ReservedProtection, Size;
        public int State, Protection, Kind;
    }

    [DllImport("kernel32")] static extern void GetCurrentThreadStackLimits(out nint low, out nint high);
    [DllImport("kernel32")] static extern nint VirtualQuery(nint at, out Memory memory, nint size);
    [DllImport("kernel32")] static extern bool TerminateProcess(nint process, uint code);

    static long After(TimeSpan time) => Environment.TickCount64 + (long)time.TotalMilliseconds;
}
