using System.Diagnostics;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace AutocadMcp.Host;

sealed class Seat(Home home, string folder, SafeFileHandle log) : IDisposable
{
    const string Ready = "AUTOCAD_MCP_SERVE: ready";
    const int Told = 1500;
    static readonly string[] Quiet =
    [
        "(setvar \"FILEDIA\" 0)",
        "(setvar \"CMDDIA\" 0)",
        "(setvar \"CMDECHO\" 0)",
        "(setvar \"REPORTERROR\" 0)",
        "(setvar \"SECURELOAD\" 1)"
    ];

    Process? process;

    public string Pipe { get; private set; } = "";
    public bool Ended => process?.HasExited == true;
    public bool WasReady => Log.Contains(Ready);
    public string Log => Read(folder);
    string Name => Path.GetFileName(folder);

    static string Folder(Home home, string name) => Path.Combine(home.Local, "consoles", name);

    public static Seat? Take(Home home, int most)
    {
        for (var i = 1; i <= most; i++)
        {
            var folder = Folder(home, i.ToString());
            Directory.CreateDirectory(folder);
            try { return new(home, folder, File.OpenHandle(Path.Combine(folder, "console.log"), FileMode.Create, FileAccess.Write, FileShare.Read)); }
            catch (IOException) { }
        }
        return null;
    }

    public void Serve(string pipes, string? drawing, TimeSpan idle)
    {
        Pipe = pipes + Name;
        var engine = home.Autocad.Engine.Unpack(home.Local).Replace('\\', '/');
        process = Start([
            $"(setvar \"TRUSTEDPATHS\" \"{engine}\")",
            $"(command \"_.NETLOAD\" \"{engine}/{EngineFiles.Name}\")",
            $"(setq AUTOCAD_MCP_PIPE \"{Pipe}\" AUTOCAD_MCP_IDLE \"{(int)idle.TotalSeconds}\")",
            "AUTOCAD_MCP_SERVE",
            "QUIT",
            "Y"
        ], drawing is null ? [] : ["/i", drawing, "/readonly"]);
    }

    public Process Start(IEnumerable<string> lines, string[] drawing, string? at = null)
    {
        var script = Path.Combine(folder, "start.scr");
        File.WriteAllText(script, string.Join('\n', [.. Quiet, .. lines, ""]), Encoding.Unicode);
        return Launch.Start(home.Autocad.Console, ["/isolate", $"autocad-mcp-{Name}", Path.Combine(folder, $"user-{home.Autocad.At.Release}"), .. drawing, "/s", script], at ?? folder, log);
    }

    public void Kill() => process?.Kill();

    public static string End(Home home, string pipe) => Read(Folder(home, pipe[(pipe.LastIndexOf('.') + 1)..])) is var text && text.Length > Told ? text[^Told..] : text;

    static string Read(string folder)
    {
        try
        {
            using var file = new FileStream(Path.Combine(folder, "console.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(file, Encoding.Unicode);
            return reader.ReadToEnd();
        }
        catch (IOException) { return ""; }
    }

    public void Dispose()
    {
        process?.Dispose();
        log.Dispose();
    }
}
