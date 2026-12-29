using System.Text;
using AutocadMcp.Ir;
using Microsoft.Win32.SafeHandles;

namespace AutocadMcp.Host;

sealed class Seat(Home home, string folder, SafeFileHandle log) : IDisposable
{
    const string Ready = "AUTOCAD_MCP_SERVE: ready", Waiting = "AUTOCAD_MCP_SCRIPT: waiting", Script = "start.scr", Mended = "mended";
    const int Told = 1500;
    static readonly string[] Quiet =
    [
        "(setvar \"FILEDIA\" 0)",
        "(setvar \"CMDDIA\" 0)",
        "(setvar \"CMDECHO\" 0)",
        "(setvar \"REPORTERROR\" 0)",
        "(setvar \"SECURELOAD\" 1)"
    ];

    Launch? console;

    public string Pipe { get; private set; } = "";
    public bool Ended => console?.Process.HasExited == true;
    public bool WasReady => Log.Contains(Ready);
    public bool Waits => Log.Contains(Waiting);
    public string Log => Read(folder);
    string Name => Path.GetFileName(folder);
    string Go => Path.Combine(folder, "go");

    static string Folder(Home home, string name) => Path.Combine(home.Local, "consoles", name);

    public static Seat? Take(Home home, int most)
    {
        for (var i = 1; i <= most; i++)
        {
            var folder = Folder(home, i.ToString());
            Directory.CreateDirectory(folder);
            SafeFileHandle? log = null;
            try
            {
                log = File.OpenHandle(Path.Combine(folder, "console.log"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read);
                File.Delete(Path.Combine(folder, Script));
                if (Directory.Exists(Path.Combine(folder, Mended))) Directory.Delete(Path.Combine(folder, Mended), true);
                RandomAccess.SetLength(log, 0);
                return new(home, folder, log);
            }
            catch (IOException) { log?.Dispose(); }
        }
        return null;
    }

    public void Serve(string pipes, string? drawing, TimeSpan idle)
    {
        Pipe = pipes + Name;
        var engine = home.Autocad.Engine.Unpack(home.Local).Replace('\\', '/');
        console = Start([
            $"(setvar \"TRUSTEDPATHS\" \"{engine}\")",
            $"(command \"_.NETLOAD\" \"{engine}/{EngineFiles.Name}\")",
            $"(setq AUTOCAD_MCP_PIPE \"{Pipe}\" AUTOCAD_MCP_IDLE \"{(int)idle.TotalSeconds}\")",
            "AUTOCAD_MCP_SERVE",
            "_.QUIT",
            "_Y"
        ], drawing is null ? [] : ["/i", ThatOpens(drawing), "/readonly", .. ImageModule(drawing)]);
    }

    string[] ImageModule(string drawing) =>
        Path.GetExtension(drawing).Equals(".dxf", StringComparison.OrdinalIgnoreCase) && Directory.GetFiles(home.Autocad.At.Folder, "acismobj*.dbx") is [var module, ..] ? ["/loadmodule", Path.GetFileName(module)] : [];

    string ThatOpens(string drawing)
    {
        if (SectionList.IsSound(drawing)) return drawing;
        var beside = Directory.CreateDirectory(Path.Combine(folder, Mended)).FullName;
        foreach (var font in Directory.GetFiles(Path.GetDirectoryName(drawing)!, "*.shx")) FileCopy.ByReading(font, Path.Combine(beside, Path.GetFileName(font)));
        var copy = Path.Combine(beside, Path.GetFileName(drawing));
        SectionList.Mend(drawing, copy);
        return copy;
    }

    public string Wait()
    {
        File.Delete(Go);
        return $"(progn (princ \"\\n{Waiting}\\n\") (while (not (findfile \"{Go.Replace('\\', '/')}\")) (command \"_.DELAY\" 20)) (princ))";
    }

    public void GoOn() => File.WriteAllText(Go, "");

    public Launch Start(IEnumerable<string> lines, string[] drawing, string? at = null)
    {
        var script = Path.Combine(folder, Script);
        File.WriteAllText(script, string.Join('\n', [.. Quiet, .. lines, ""]), Encoding.Unicode);
        return Launch.Start(home.Autocad.Console, ["/isolate", $"autocad-mcp-{Name}", Path.Combine(folder, $"user-{home.Autocad.At.Release}"), .. drawing, "/s", script], at ?? folder, log);
    }

    public void LetGo() => console?.LetGo();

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
        console?.Dispose();
        log.Dispose();
    }
}
