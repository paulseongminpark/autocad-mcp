using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace AutocadMcp.Host;

public sealed partial class Engines(string folder)
{
    public const string NoneFits = "NO_ENGINE_FOR_AUTOCAD";

    public string Folder => folder;

    IEnumerable<EngineFiles> All => Directory.Exists(folder) ? Directory.GetDirectories(folder).OrderDescending(StringComparer.Ordinal).Select(year => new EngineFiles(year)) : [];

    public EngineFiles? Newest => All.FirstOrDefault(engine => engine.Present);

    public string Offer => All.Reverse().SelectMany(engine => Installation.ServedBy(engine.Year)).ToArray() is { Length: > 0 } years ? $"there are engines for AutoCAD {string.Join(", ", years)}" : $"there is no engine under {folder}";

    public EngineFiles? For(Version release) => Installation.EngineOf(release) is { } year ? All.FirstOrDefault(engine => engine.Year == year) : null;

    public EngineFiles For(IWindow window)
    {
        var release = Version.Parse(Release().Match(window.Version ?? "") is { Success: true } said ? said.Value : throw new EngineFailure(NoneFits, $"the AutoCAD window does not tell its version ({window.Version})"));
        return For(release) ?? throw Missing(release, "the open window");
    }

    public EngineFailure Missing(Version release, string where) => new(NoneFits, $"{Installation.Named(release)} ({where}) has no engine here; {Offer}");

    [GeneratedRegex(@"^\d+\.\d+")]
    private static partial Regex Release();
}

public sealed class EngineFiles(string folder)
{
    public const string Name = "AutocadMcp.Engine.dll";
    readonly Lazy<string> version = new(() => Hash(folder));
    readonly Lazy<string> sha256 = new(() => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(folder, Name)))));

    public string Year => Path.GetFileName(folder);
    public bool Present => File.Exists(Path.Combine(folder, Name));
    public string Version => version.Value;
    public string Sha256 => sha256.Value;
    public string? Build => FileVersionInfo.GetVersionInfo(Path.Combine(folder, Name)).ProductVersion;

    public string Unpack(string local)
    {
        var target = Path.Combine(local, "engine", Version);
        if (Directory.Exists(target)) return target;
        var made = $"{target}.{Environment.ProcessId}.{Environment.CurrentManagedThreadId}";
        Directory.CreateDirectory(made);
        foreach (var file in Directory.GetFiles(folder)) FileCopy.ByReading(file, Path.Combine(made, Path.GetFileName(file)));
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
