using System.Diagnostics;

namespace AutocadMcp.Engine;

static class Deadline
{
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

    public static void EndTheProcessWhenPassed(Func<bool> isWaitedFor) => new Thread(() =>
    {
        for (var left = long.MaxValue; ; Thread.Sleep(Look))
        {
            var end = Volatile.Read(ref due);
            left = end == long.MaxValue || Volatile.Read(ref saving) || isWaitedFor() ? long.MaxValue : Math.Min(left, After(Alone));
            if (Environment.TickCount64 >= Math.Min(end, left)) Process.GetCurrentProcess().Kill();
        }
    }) { IsBackground = true }.Start();

    static long After(TimeSpan time) => Environment.TickCount64 + (long)time.TotalMilliseconds;
}
