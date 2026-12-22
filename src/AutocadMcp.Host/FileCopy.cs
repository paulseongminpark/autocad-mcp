namespace AutocadMcp.Host;

public static class FileCopy
{
    public static void ByReading(string from, string to)
    {
        using (var source = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var target = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            source.CopyTo(target, 1 << 20);
        File.SetLastWriteTimeUtc(to, File.GetLastWriteTimeUtc(from));
    }
}
