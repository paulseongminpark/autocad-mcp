using System.Globalization;
using Microsoft.Win32;

namespace AutocadMcp.Compare;

sealed class Settings : IDisposable
{
    public const string Profile = "autocad-mcp-compare";

    readonly RegistryKey release, profiles;
    readonly Branch before;
    readonly string product, current, common;
    readonly byte[] commonBefore;

    public Settings(Version version, string copy)
    {
        release = Registry.CurrentUser.OpenSubKey($@"Software\Autodesk\AutoCAD\R{version.ToString(2)}", true) ?? throw new InvalidOperationException($"AutoCAD R{version.ToString(2)} never ran for this user");
        product = release.GetSubKeyNames().First(name => name.Contains("101:"));
        Language = CultureInfo.GetCultureInfo(int.Parse(product.Split(':')[1], NumberStyles.HexNumber)).Name;
        profiles = release.OpenSubKey($@"{product}\Profiles", true)!;
        current = (string)profiles.GetValue("")!;
        if (current == Profile) throw new InvalidOperationException($"an earlier run was cut off and left {Profile} as the current profile; choose your own under OPTIONS, Profiles in AutoCAD");
        profiles.DeleteSubKeyTree(Profile, false);
        before = Branch.Of(release);

        var from = Path.Combine((string)before.Keys[product].Values["RoamableRootFolder"].Value, "Support");
        common = Path.Combine(from, "Profiles", "FixedProfile.aws");
        commonBefore = File.ReadAllBytes(common);
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(copy, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.WriteAllBytes(to, File.ReadAllBytes(file));
        }

        var user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string[] spellings = [from, from.Replace(user, "%UserProfile%", StringComparison.OrdinalIgnoreCase), @"%RoamableRootFolder%\Support"];
        using var own = profiles.CreateSubKey(Profile);
        before.Keys[product].Keys["Profiles"].Keys[current].With(text => spellings.Aggregate(text, (t, spelling) => t.Replace(spelling, copy, StringComparison.OrdinalIgnoreCase))).WriteTo(own);
    }

    public string Language { get; }
    public bool ChangedByOthers { get; set; }

    public void GiveBackProfile() => profiles.SetValue("", current);

    public void Dispose()
    {
        GiveBackProfile();
        profiles.DeleteSubKeyTree(Profile, false);
        if (ChangedByOthers) Console.WriteLine("another AutoCAD ran at the same time, so the recent files and counters AutoCAD keeps outside the profile stay as this window left them");
        else
        {
            before.Keys[product].Keys["Profiles"] = Branch.Of(profiles);
            before.WriteTo(release);
            File.WriteAllBytes(common, commonBefore);
        }
        profiles.Dispose();
        release.Dispose();
    }
}
