using Microsoft.Win32;

namespace AutocadMcp.Host;

public static class Fonts
{
    const string Settings = @"Software\Autodesk\AutoCAD";

    public static string Seen(Installation at, string? drawing)
    {
        var searched = Searched(at).ToArray();
        var beside = drawing is null ? [] : In(Path.GetDirectoryName(Path.GetFullPath(drawing))!);
        return string.Join('\n', [.. beside, .. searched, .. searched.SelectMany(In), .. OfWindows()]);
    }

    static IEnumerable<string> OfWindows() =>
        ((string[])[Environment.GetFolderPath(Environment.SpecialFolder.Fonts), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Windows", "Fonts")])
            .Select(folder => $"{Directory.GetLastWriteTimeUtc(folder).Ticks}");

    static IEnumerable<string> In(string folder) => !Directory.Exists(folder) ? []
        : new DirectoryInfo(folder).EnumerateFiles("*.shx").Select(f => $"{f.Name.ToLowerInvariant()} {f.Length} {f.LastWriteTimeUtc.Ticks}").Order(StringComparer.Ordinal);

    static IEnumerable<string> Searched(Installation at)
    {
        var release = $@"{Settings}\R{at.Release.ToString(2)}";
        using var installed = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(release);
        var product = installed?.GetSubKeyNames().FirstOrDefault(name => Value(Microsoft.Win32.Registry.LocalMachine, $@"{release}\{name}", "AcadLocation") is { } folder && Path.TrimEndingDirectorySeparator(folder).Equals(at.Folder, StringComparison.OrdinalIgnoreCase));
        var profiles = $@"{release}\{product}\Profiles";
        var profile = $@"{profiles}\{Value(Microsoft.Win32.Registry.CurrentUser, profiles, "")}";
        return (Value(Microsoft.Win32.Registry.CurrentUser, $@"{profile}\General", "ACAD") ?? Path.Combine(at.Folder, "Fonts")).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    static string? Value(RegistryKey root, string path, string name)
    {
        using var key = root.OpenSubKey(path);
        return key?.GetValue(name) as string;
    }
}
