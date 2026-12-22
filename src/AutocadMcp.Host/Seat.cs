using System.Diagnostics;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace AutocadMcp.Host;

sealed class Seat(string folder, SafeFileHandle log) : IDisposable
{
    static readonly string[] Quiet =
    [
        "(setvar \"FILEDIA\" 0)",
        "(setvar \"CMDDIA\" 0)",
        "(setvar \"CMDECHO\" 0)",
        "(setvar \"REPORTERROR\" 0)",
        "(setvar \"SECURELOAD\" 1)"
    ];

    public string Name => Path.GetFileName(folder);

    public static string Folder(Home home, string name) => Path.Combine(home.Local, "consoles", name);

    public static Seat? Take(Home home, int most)
    {
        for (var i = 1; i <= most; i++)
        {
            var folder = Folder(home, i.ToString());
            Directory.CreateDirectory(folder);
            try { return new(folder, File.OpenHandle(Path.Combine(folder, "console.log"), FileMode.Create, FileAccess.Write, FileShare.Read | FileShare.Inheritable)); }
            catch (IOException) { }
        }
        return null;
    }

    public Process Serve(Home home, string pipe, string? drawing, TimeSpan idle)
    {
        var engine = home.Autocad.Engine.Unpack(home.Local).Replace('\\', '/');
        return Start(home, [
            $"(setvar \"TRUSTEDPATHS\" \"{engine}\")",
            $"(command \"_.NETLOAD\" \"{engine}/{EngineFiles.Name}\")",
            $"(setq AUTOCAD_MCP_PIPE \"{pipe}\" AUTOCAD_MCP_IDLE \"{(int)idle.TotalSeconds}\")",
            "AUTOCAD_MCP_SERVE",
            "QUIT",
            "Y"
        ], drawing is null ? [] : ["/i", drawing, "/readonly"]);
    }

    public Process Start(Home home, IEnumerable<string> lines, string[] drawing)
    {
        var script = Path.Combine(folder, "start.scr");
        File.WriteAllText(script, string.Join('\n', [.. Quiet, .. lines, ""]), Encoding.Unicode);
        return Launch.Start(home.Autocad.Console, ["/isolate", $"autocad-mcp-{Name}", Path.Combine(folder, $"user-{home.Autocad.At.Release}"), .. drawing, "/s", script], folder, log);
    }

    public static string Log(Home home, string name)
    {
        try
        {
            using var file = new FileStream(Path.Combine(Folder(home, name), "console.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(file, Encoding.Unicode);
            return reader.ReadToEnd();
        }
        catch (IOException) { return ""; }
    }

    public void Dispose() => log.Dispose();
}
