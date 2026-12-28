using AutocadMcp.Ir;

namespace AutocadMcp.Host;

public static class FileCopy
{
    public static string? ThatOpens(string from, string to)
    {
        if (!SectionList.IsSound(from))
        {
            SectionList.Mend(from, to);
            return SectionList.Mended(from);
        }
        ByReading(from, to);
        return null;
    }

    public static void ByReading(string from, string to)
    {
        using (var source = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var target = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            source.CopyTo(target, 1 << 20);
        File.SetLastWriteTimeUtc(to, File.GetLastWriteTimeUtc(from));
    }

    public static async Task Released(string path)
    {
        for (var i = 0; i < 100 && Held(path); i++) await Task.Delay(20);
    }

    static bool Held(string path)
    {
        try { new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None).Dispose(); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException) { }
        catch (IOException) { return true; }
        return false;
    }
}
