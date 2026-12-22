using System.Diagnostics;
using Microsoft.Win32;

namespace AutocadMcp.Host;

public sealed record Installation(string Folder, Version Release)
{
    const string Program = "accoreconsole.exe", Products = @"SOFTWARE\Autodesk\AutoCAD";
    static readonly (int Major, int Minor, string Year)[] Years = [(25, 0, "2025"), (25, 1, "2026"), (26, 0, "2027")];

    public string Console => Path.Combine(Folder, Program);
    public string Name => Named(Release);
    public string FileVersion => FileVersionInfo.GetVersionInfo(Console) is var made ? $"{made.FileMajorPart}.{made.FileMinorPart}.{made.FileBuildPart}.{made.FilePrivatePart}" : "";

    public static string? YearOf(Version release) => Years.FirstOrDefault(y => (y.Major, y.Minor) == (release.Major, release.Minor)).Year;

    public static string? EngineOf(Version release) => Years.FirstOrDefault(y => y.Major == release.Major).Year;

    public static IEnumerable<string> ServedBy(string engine) => Years.Where(y => EngineOf(new(y.Major, y.Minor)) == engine).Select(y => y.Year);

    public static string Named(Version release) => $"AutoCAD {YearOf(release) ?? $"R{release.ToString(2)}"}";

    public static Installation? At(string place)
    {
        var console = Path.GetFileName(place).Equals(Program, StringComparison.OrdinalIgnoreCase) ? place : Path.Combine(place, Program);
        if (!File.Exists(console)) return null;
        var made = FileVersionInfo.GetVersionInfo(console);
        return new(Path.GetDirectoryName(Path.GetFullPath(console))!, new(made.FileMajorPart, made.FileMinorPart));
    }

    public static IEnumerable<IEnumerable<Installation>> Known()
    {
        yield return Seen(Registered().Concat(Usual()));
        yield return Seen((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    static IEnumerable<Installation> Seen(IEnumerable<string> folders) => folders.Select(At).OfType<Installation>();

    static IEnumerable<string> Registered()
    {
        using var products = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(Products);
        foreach (var release in products?.GetSubKeyNames() ?? [])
        {
            using var held = products!.OpenSubKey(release);
            foreach (var name in held?.GetSubKeyNames() ?? [])
            {
                using var product = held!.OpenSubKey(name);
                if (product?.GetValue("AcadLocation") is string { Length: > 0 } folder) yield return folder;
            }
        }
    }

    static string[] Usual()
    {
        var maker = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Autodesk");
        return Directory.Exists(maker) ? Directory.GetDirectories(maker, "AutoCAD *") : [];
    }
}
