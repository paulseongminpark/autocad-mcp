using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace AutocadMcp.Host;

public sealed class Autocad(string folder, string engines)
{
    const string Engine = "AutocadMcp.Engine.dll";
    readonly Lazy<string> version = new(() => Hash(engines));
    readonly Lazy<Maker> maker = new(() =>
    {
        var console = Path.Combine(folder, "accoreconsole.exe");
        var made = FileVersionInfo.GetVersionInfo(console);
        return new(console, $"{made.FileMajorPart}.{made.FileMinorPart}.{made.FileBuildPart}.{made.FilePrivatePart}", Engine, Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(engines, Engine)))));
    });

    public string Console => Path.Combine(folder, "accoreconsole.exe");
    public string Window => Path.Combine(folder, "acad.exe");
    public string Version => version.Value;
    public Maker Maker => maker.Value;

    public static Autocad Find(string prebuilt)
    {
        var years = Directory.Exists(prebuilt) ? Directory.GetDirectories(prebuilt).Select(p => Path.GetFileName(p)).OrderDescending().ToArray() : [];
        foreach (var year in years)
        {
            var found = new Autocad(Home.Setting("AUTOCAD_MCP_AUTOCAD") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Autodesk", $"AutoCAD {year}"), Path.Combine(prebuilt, year));
            if (File.Exists(found.Console)) return found;
        }
        throw new EngineFailure("AUTOCAD_NOT_FOUND", years.Length == 0 ? $"no engine under {prebuilt}" : $"AutoCAD {string.Join(" or ", years)} is not installed; set AUTOCAD_MCP_AUTOCAD to its folder");
    }

    public string Unpack(string local)
    {
        var target = Path.Combine(local, "engine", Version);
        if (Directory.Exists(target)) return target;
        var made = $"{target}.{Environment.ProcessId}.{Environment.CurrentManagedThreadId}";
        Directory.CreateDirectory(made);
        foreach (var file in Directory.GetFiles(engines)) FileCopy.ByReading(file, Path.Combine(made, Path.GetFileName(file)));
        try { Directory.Move(made, target); }
        catch (IOException) when (Directory.Exists(target)) { Directory.Delete(made, true); }
        return target;
    }

    static string Hash(string folder)
    {
        using var all = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var file in Directory.GetFiles(folder).Order(StringComparer.Ordinal))
        {
            all.AppendData(Encoding.UTF8.GetBytes(Path.GetFileName(file)));
            all.AppendData(File.ReadAllBytes(file));
        }
        return Convert.ToHexStringLower(all.GetHashAndReset())[..12];
    }
}
