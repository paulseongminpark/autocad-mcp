using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Autodesk.AutoCAD.DatabaseServices;

namespace AutocadMcp.Engine;

sealed class LentPattern : IDisposable
{
    static readonly string Folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "autocad_mcp_patterns")).FullName;

    readonly LentFolder searched = new(Folder);
    readonly string name, alias;

    public LentPattern(string name, string[] rows)
    {
        this.name = name;
        alias = $"M{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', rows))))[..16]}";
        var file = Path.Combine(Folder, alias + ".pat");
        if (File.Exists(file)) return;
        var draft = Path.Combine(Folder, Path.GetRandomFileName());
        File.WriteAllLines(draft, [$"*{alias}", .. rows]);
        File.Move(draft, file, true);
    }

    public void Set(Hatch hatch) => hatch.SetHatchPattern(HatchPatternType.CustomDefined, alias);

    public void Name(Hatch hatch) => Autodesk.AutoCAD.Runtime.Interop.Check(acdbSetPatternName(hatch.UnmanagedObject, name));

    public void Dispose() => searched.Dispose();

    public static string[]? Rows(string file, string name)
    {
        string[]? rows = null;
        foreach (var line in Read(file).Split('\n').Select(l => l.Split(';')[0].Trim()).Where(l => l.Length > 0))
            if (line[0] == '*')
            {
                if (rows is not null) return rows;
                if (new[] { line[1..], line[1..].Split(',')[0] }.Any(title => title.Trim().Equals(name, StringComparison.OrdinalIgnoreCase))) rows = [];
            }
            else if (rows is not null) rows = [.. rows, line];
        return rows;
    }

    static string Read(string file)
    {
        var bytes = File.ReadAllBytes(file);
        try
        {
            using var text = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false, true), true);
            return text.ReadToEnd();
        }
        catch (DecoderFallbackException) { return CodePagesEncodingProvider.Instance.GetEncoding(0)!.GetString(bytes); }
    }

    [DllImport(Libraries.Acdb, EntryPoint = "?acdbSetPatternName@@YA?AW4ErrorStatus@Acad@@PEAVAcDbHatch@@PEB_W@Z", CharSet = CharSet.Unicode)]
    static extern int acdbSetPatternName(nint hatch, string name);
}
