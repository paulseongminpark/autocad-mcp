using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AutocadMcp.Host;

namespace AutocadMcp.Tests;

public sealed class WindowTests
{
    readonly RouterBench bench = new();
    readonly FakeWindow window = new();

    async Task<(int Code, JsonObject Told)> Run(params string[] args)
    {
        bench.Window = window;
        return await bench.Run(args);
    }

    [Theory]
    [InlineData("-HostMode", "full_autocad", "-Operation", "inspect.layers")]
    [InlineData("-Operation", "live.selection")]
    [InlineData("-Intent", "active_document", "-Operation", "inspect.layers")]
    [InlineData("-Intent", "active_document", "-Operation", "inspect.layers", "-WriteMode", "read")]
    [InlineData("-Intent", "Live_AutoCAD", "-Operation", "write.line")]
    public async Task Without_a_window_nothing_is_started(params string[] args)
    {
        var (code, told) = await bench.Run(args);
        Assert.Equal((-11, "NO_ACTIVE_AUTOCAD", "active_document", false), (code, (string)told["status"]!, (string)told["input_kind"]!, (bool)told["executed"]!));
        Assert.Equal("FULL_AUTOCAD_DOCUMENT_IDENTITY_UNBOUND", (string)told["limitation_code"]!);
        Assert.Empty(bench.Orders);
    }

    [Fact]
    public async Task A_window_without_a_drawing_is_refused()
    {
        window.Drawing = null;
        Assert.Equal(-12, (await Run("-Operation", "live.selection")).Code);
        Assert.Equal("NO_ACTIVE_DOCUMENT", (string)(await Run("-WriteMode", "live_edit", "-Script", bench.Write("s.scr", "LINE\n"))).Told["status"]!);
        Assert.True(window.Closed);
    }

    [Fact]
    public async Task Another_open_drawing_is_never_touched()
    {
        var wanted = bench.Drawing();
        var (code, job) = await Run("-Operation", "live.selection", "-InputPath", wanted);
        Assert.Equal((-13, "ACTIVE_DOCUMENT_MISMATCH", wanted, window.Drawing), (code, (string)job["status"]!, (string)job["requested_input"]!, (string)job["active_document"]!));
        var (_, script) = await Run("-WriteMode", "live_edit", "-Script", bench.Write("s.scr", "LINE\n"), "-InputPath", wanted);
        Assert.Equal("ACTIVE_DOCUMENT_MISMATCH", (string)script["status"]!);
        Assert.Empty(window.Sent);
    }

    [Theory]
    [InlineData("read")]
    [InlineData("write_copy")]
    [InlineData("write_original")]
    public async Task The_open_drawing_is_not_saved_from_here(string mode)
    {
        var (code, told) = await Run("-HostMode", "full_autocad", "-Operation", "write.line", "-WriteMode", mode);
        Assert.Equal((-17, "WRITE_MODE_UNSUPPORTED"), (code, (string)told["status"]!));
        Assert.Empty(window.Sent);
    }

    [Theory]
    [InlineData("read")]
    [InlineData("write_copy")]
    [InlineData("write_original")]
    public async Task A_script_that_is_not_to_change_the_open_drawing_is_not_sent_to_it(string mode)
    {
        var (code, told) = await Run("-HostMode", "full_autocad", "-Script", bench.Write("s.scr", "QSAVE\n"), "-WriteMode", mode);
        Assert.Equal((-17, "WRITE_MODE_UNSUPPORTED"), (code, (string)told["status"]!));
        Assert.Empty(window.Sent);
    }

    [Theory]
    [InlineData("-Intent", "active_document", "-WriteMode", "write_copy")]
    [InlineData("-Intent", "active_document", "-WriteMode", "read")]
    [InlineData("-Intent", "live_autocad", "-WriteMode", "write_copy")]
    [InlineData("-Intent", "live_autocad", "-HostMode", "coreconsole")]
    public async Task What_is_asked_for_a_copy_runs_on_a_copy_whatever_the_intent_names(params string[] args)
    {
        var drawing = bench.Drawing();
        var (code, script) = await Run(["-InputPath", drawing, "-Script", bench.Write("s.scr", "QSAVE\n"), .. args]);
        Assert.Equal((0, "custom_script_ran", (string)script["staged_input"]!), (code, (string)script["status"]!, bench.Scripts.Single().Drawing));
        var (_, job) = await Run(["-InputPath", drawing, "-Operation", "write.line", .. args]);
        Assert.Equal(("ok", !args.Contains("read")), ((string)job["status"]!, (bool)job["save_command_issued"]!));
        Assert.Equal("original", File.ReadAllText(drawing));
        Assert.Empty(window.Sent);
    }

    [Theory]
    [InlineData("-HostMode", "full_autocad")]
    [InlineData("-Intent", "active_document")]
    [InlineData("-Intent", "active_document", "-HostMode", "full_autocad")]
    [InlineData("-WriteMode", "live_edit")]
    [InlineData("-WriteMode", "live_edit", "-HostMode", "full_autocad")]
    public async Task A_script_for_the_open_drawing_is_sent_to_it(params string[] args)
    {
        var (code, told) = await Run(["-Script", bench.Write("s.scr", "LINE\n"), .. args]);
        Assert.Equal((0, "command_sent_async", "live_edit"), (code, (string)told["status"]!, (string)told["write_mode"]!));
        Assert.Single(window.Sent);
    }

    [Theory]
    [InlineData("-Operation", "live.selection")]
    [InlineData("-WriteMode", "live_edit", "-Script", "s.scr")]
    public async Task A_window_in_the_middle_of_a_command_is_left_alone(params string[] args)
    {
        window.Asking = int.MaxValue;
        var (code, told) = await Run([.. args.Select(a => a == "s.scr" ? bench.Write(a, "LINE\n") : a)]);
        Assert.Equal((-15, "FULL_AUTOCAD_BUSY_BEFORE_SEND"), (code, (string)told["status"]!));
        Assert.Empty(window.Sent);
        Assert.True(window.Closed);
    }

    [Fact]
    public async Task A_command_that_ends_soon_is_waited_for()
    {
        window.Asking = 3;
        var (code, _) = await Run("-WriteMode", "live_edit", "-Script", bench.Write("s.scr", "LINE\n"));
        Assert.Equal(0, code);
        Assert.Single(window.Sent);
    }

    [Fact]
    public void A_busy_window_still_tells_its_state()
    {
        window.Asking = 2;
        var busy = Operating.Seen(window);
        Assert.Equal(("26.0", false, null), ((string?)busy["autocad_version"], (bool)busy["idle"]!, (string?)busy["active_document"]));
        Assert.Contains("middle of a command", (string?)busy["reason"]);
        var idle = Operating.Seen(window);
        Assert.Equal((true, @"C:\open\열린 도면.dwg"), ((bool)idle["idle"]!, (string?)idle["active_document"]));
        Assert.False(idle.ContainsKey("reason"));
    }

    [Fact]
    public async Task A_window_no_engine_is_built_for_is_left_alone()
    {
        var (code, told) = await Run("-Operation", "live.selection");
        Assert.Equal((-20, "NO_ENGINE_FOR_AUTOCAD", false), (code, (string)told["status"]!, (bool)told["executed"]!));
        Assert.Empty(window.Sent);
    }

    [Theory]
    [InlineData(null, "an earlier version")]
    [InlineData("1.9.0+abc", "1.9.0+abc")]
    [InlineData("", null)]
    public async Task An_engine_from_before_an_update_is_told(string? build, string? named)
    {
        var engine = Path.Combine(Directory.CreateDirectory(Path.Combine(bench.Folder, "home", "prebuilt", "2027")).FullName, EngineFiles.Name);
        FileCopy.ByReading(typeof(Home).Assembly.Location, engine);
        window.Does = commands => File.WriteAllText(Slot(commands), new JsonObject { ["build"] = build == "" ? Home.Build : build, ["status"] = "ok" }.ToJsonString());
        var (code, told) = await Run("-HostMode", "full_autocad", "-Operation", "write.line", "-WriteMode", "live_edit");
        Assert.True((code, (string)told["status"]!) == (0, "ok"), told.ToJsonString());
        Assert.Equal(named is null ? null : $"this window still runs the engine of {named}; restart AutoCAD to use {Home.Build}", (string?)told["restart_autocad"]);

        static string Slot(string commands) => Regex.Match(commands, "AUTOCAD_MCP_JOB_OUT \"([^\"]+)\"").Groups[1].Value;
    }

    [Fact]
    public async Task A_script_is_sent_as_it_is_written()
    {
        var script = bench.Write("s.scr", "LINE\r\n0,0\r\n1,1\r\n\r\n");
        var (code, told) = await Run("-WriteMode", "live_edit", "-Script", script);
        Assert.Equal((0, "command_sent_async", "full_autocad_com_active_document", window.Drawing), (code, (string)told["status"]!, (string)told["host"]!, (string)told["active_document"]!));
        Assert.Equal(["LINE\n0,0\n1,1\n\n"], window.Sent);
        Assert.Equal(File.ReadAllBytes(script), File.ReadAllBytes((string)told["script"]!));
    }

    [Fact]
    public async Task A_window_that_refuses_a_script_is_told()
    {
        window.Does = _ => throw new COMException("AutoCAD is busy");
        var (code, told) = await Run("-WriteMode", "live_edit", "-Script", bench.Write("s.scr", "LINE\n"));
        Assert.Equal((-14, "SENDCOMMAND_FAILED", "AutoCAD is busy"), (code, (string)told["status"]!, (string)told["detail"]!));
    }

    [Fact]
    public async Task An_automation_server_in_another_process_is_driven()
    {
        var id = Guid.NewGuid().ToString("B");
        var log = Path.Combine(bench.Folder, "sent.txt");
        var script = bench.Write("server.ps1", Server.Replace("CLASS_ID", id).Replace("LOG_FILE", log));
        File.WriteAllText(script, File.ReadAllText(script), new UTF8Encoding(true));
        using var server = Process.Start(new ProcessStartInfo("powershell.exe", ["-NoProfile", "-STA", "-ExecutionPolicy", "Bypass", "-File", script]) { RedirectStandardOutput = true, CreateNoWindow = true })!;
        try
        {
            Assert.Equal("ready", await server.StandardOutput.ReadLineAsync(TestContext.Current.CancellationToken));
            using var found = Window.Attach(id);
            Assert.NotNull(found);
            Assert.Equal("26.0s (LMS Tech)", found.Version);
            Assert.Equal(@"C:\열린 도면.dwg", found.Drawing);
            Assert.True(found.Idle);
            found.Send("(princ \"한글\")\n");
            Assert.Equal("(princ \"한글\")\n", File.ReadAllText(log));
            Assert.Equal("eInvalidInput", Assert.Throws<COMException>(() => found.Send("fail")).Message);
        }
        finally { server.Kill(); }
        Assert.Null(Window.Attach(Guid.NewGuid().ToString("B")));
    }

    const string Server = """
        Add-Type -ReferencedAssemblies System.Windows.Forms -TypeDefinition @'
        using System;
        using System.IO;
        using System.Runtime.InteropServices;
        [ComVisible(true), ClassInterface(ClassInterfaceType.AutoDispatch)] public class Document {
            public string FullName { get { return @"C:\열린 도면.dwg"; } }
            public string Name { get { return "열린 도면.dwg"; } }
            public void SendCommand(string text) {
                if (text == "fail") throw new COMException("eInvalidInput", unchecked((int)0x80210003));
                File.WriteAllText(@"LOG_FILE", text);
            }
        }
        [ComVisible(true), ClassInterface(ClassInterfaceType.AutoDispatch)] public class State { public bool IsQuiescent { get { return true; } } }
        [ComVisible(true), ClassInterface(ClassInterfaceType.AutoDispatch)] public class Program {
            public string Version { get { return "26.0s (LMS Tech)"; } }
            public object ActiveDocument { get { return new Document(); } }
            public object GetAcadState() { return new State(); }
        }
        [ComImport, Guid("00000016-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] public interface IMessageFilter {
            [PreserveSig] int HandleInComingCall(int type, IntPtr task, int ticks, IntPtr info);
            [PreserveSig] int RetryRejectedCall(IntPtr task, int ticks, int reason);
            [PreserveSig] int MessagePending(IntPtr task, int ticks, int type);
        }
        public class Busy : IMessageFilter {
            int calls;
            public int HandleInComingCall(int type, IntPtr task, int ticks, IntPtr info) { return ++calls % 2 == 1 ? 2 : 0; }
            public int RetryRejectedCall(IntPtr task, int ticks, int reason) { return -1; }
            public int MessagePending(IntPtr task, int ticks, int type) { return 2; }
        }
        public static class Host {
            [DllImport("oleaut32")] static extern int RegisterActiveObject([MarshalAs(UnmanagedType.IUnknown)] object made, ref Guid id, uint how, out uint cookie);
            [DllImport("ole32")] static extern int CoRegisterMessageFilter(IMessageFilter given, out IMessageFilter old);
            public static void Run() {
                var id = new Guid("CLASS_ID"); uint cookie; IMessageFilter old;
                Marshal.ThrowExceptionForHR(CoRegisterMessageFilter(new Busy(), out old));
                Marshal.ThrowExceptionForHR(RegisterActiveObject(new Program(), ref id, 0, out cookie));
                Console.Out.WriteLine("ready"); Console.Out.Flush();
                System.Windows.Forms.Application.Run();
            }
        }
        '@
        [Host]::Run()
        """;
}
