using System.Runtime.CompilerServices;
using System.Text;

[assembly: AssemblyFixture(typeof(AutocadMcp.Tests.Scratch))]

namespace AutocadMcp.Tests;

public sealed class Scratch : IAsyncDisposable
{
    static readonly DirectoryInfo Root = Directory.CreateTempSubdirectory("autocad-mcp-tests-");
    static int made;

    [ModuleInitializer]
    internal static void SettingsOfThisPcDoNotCount()
    {
        foreach (var name in (string[])["RUNS", "HOME", "CONSOLES"]) Environment.SetEnvironmentVariable($"AUTOCAD_MCP_{name}", null);
        Environment.SetEnvironmentVariable("AUTOCAD_MCP_IDLE", "5");
    }

    public static string New(string name) => Root.CreateSubdirectory($"{name} {Interlocked.Increment(ref made)}").FullName;

    public async ValueTask DisposeAsync()
    {
        for (var tries = 0; ; tries++)
        {
            try { ClearAllButDrawings(Root); return; }
            catch (Exception e) when (tries < 240 && e is IOException or UnauthorizedAccessException) { await Task.Delay(250); }
        }
    }

    static void ClearAllButDrawings(DirectoryInfo folder)
    {
        foreach (var file in folder.EnumerateFiles().Where(f => !IsDrawing(f)))
        {
            file.Attributes = FileAttributes.Normal;
            file.Delete();
        }
        foreach (var inner in folder.EnumerateDirectories()) ClearAllButDrawings(inner);
        if (!folder.EnumerateFileSystemInfos().Any()) folder.Delete();
    }

    static bool IsDrawing(FileInfo file)
    {
        if (file.Extension.ToLowerInvariant() is not (".dwg" or ".dxf" or ".bak")) return false;
        using var from = file.OpenRead();
        var start = new byte[4];
        return file.Extension is ".dxf" || from.Read(start) == 4 && Encoding.ASCII.GetString(start) is "AC10";
    }
}
