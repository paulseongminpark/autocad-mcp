using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AutocadMcp.Engine;

namespace AutocadMcp.Tests
{
    public sealed class DeadlineTests
    {
        const string How = "AUTOCAD_MCP_TESTS_END", StackIsFull = "the stack is full while the heap is locked", AutocadGivesUp = "AutoCAD gives up";

        [DllImport("kernel32")] static extern nint GetProcessHeap();
        [DllImport("kernel32")] static extern bool HeapLock(nint heap);

        [Theory]
        [InlineData(StackIsFull, 0xC00000FD)]
        [InlineData(AutocadGivesUp, 0xE0000002)]
        public async Task The_process_ends_at_once_when(string how, uint code)
        {
            var start = new ProcessStartInfo(Environment.ProcessPath!) { Environment = { ["DOTNET_STARTUP_HOOKS"] = typeof(DeadlineTests).Assembly.Location, [How] = how }, RedirectStandardError = true };
            using var process = Process.Start(start)!;
            try { await process.WaitForExitAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken); }
            finally { process.Kill(); }
            Assert.Equal(code, (uint)process.ExitCode);
        }

        internal static void End()
        {
            using var looked = new CountdownEvent(2);
            using var later = Deadline.Within(TimeSpan.FromMinutes(5));
            Deadline.EndTheProcessWhenPassed(() => looked.IsSet || looked.Signal() || true);
            Deadline.EndTheProcessWhenAutocadGivesUp();
            if (Environment.GetEnvironmentVariable(How) == AutocadGivesUp)
                try { throw new SEHException(); }
                catch (SEHException) { Environment.Exit(0); }
            Deeper(1);
            looked.Wait();
            using var locked = new ManualResetEventSlim();
            new Thread(() =>
            {
                HeapLock(GetProcessHeap());
                locked.Set();
                Thread.Sleep(Timeout.Infinite);
            }) { IsBackground = true }.Start();
            locked.Wait();
            Deeper(int.MaxValue);
        }

        [MethodImpl(MethodImplOptions.NoOptimization | MethodImplOptions.NoInlining)]
        static int Deeper(int left) => left == 0 ? 0 : Deeper(left - 1) + 1;
    }
}

static class StartupHook
{
    public static void Initialize() => AutocadMcp.Tests.DeadlineTests.End();
}
