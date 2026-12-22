using System.Diagnostics;

namespace AutocadMcp.Engine;

static class Deadline
{
    static readonly TimeSpan Look = TimeSpan.FromSeconds(1);
    static long due = long.MaxValue;

    public static void In(TimeSpan time) => Volatile.Write(ref due, Environment.TickCount64 + (long)time.TotalMilliseconds);

    public static void Lift() => Volatile.Write(ref due, long.MaxValue);

    public static void EndTheProcessWhenPassed() => new Thread(() =>
    {
        while (Environment.TickCount64 < Volatile.Read(ref due)) Thread.Sleep(Look);
        Process.GetCurrentProcess().Kill();
    }) { IsBackground = true }.Start();
}
