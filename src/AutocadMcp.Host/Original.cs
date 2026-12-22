using AutocadMcp.Ir;

namespace AutocadMcp.Host;

public sealed class Original
{
    readonly string path, folder;

    public string Sha256 { get; }

    public Original(string path, string folder)
    {
        (this.path, this.folder) = (Path.GetFullPath(path), folder);
        try { using var alone = new FileStream(this.path, FileMode.Open, FileAccess.ReadWrite, FileShare.None); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new EngineFailure("ORIGINAL_NOT_WRITABLE", e.Message); }
        Sha256 = Digest.OfFile(this.path);
    }

    public string Beside() => Path.Combine(Path.GetDirectoryName(path)!, $"{Path.GetFileNameWithoutExtension(path)}.{Guid.NewGuid().ToString("N")[..8]}{Extension(path)}");

    public static string Extension(string drawing) => Path.GetExtension(drawing).Equals(".dxf", StringComparison.OrdinalIgnoreCase) ? ".dxf" : ".dwg";

    public string Backup() => Path.Combine(Path.GetDirectoryName(path)!, $"{Path.GetFileNameWithoutExtension(path)}.{DateTime.Now:yyyyMMdd_HHmmss_fff}.bak");

    public async Task Replace(string made, string backup, IEngine engine, CancellationToken stop)
    {
        try
        {
            await MustOpen(made, engine, stop);
            if (Digest.OfFile(path) != Sha256) throw Kept("it changed while the new drawing was made");
            Keep(backup);
            File.Move(made, path, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw Kept(e.Message); }
    }

    public async Task<bool> ChangeInPlace(string backup, Func<Task<bool>> change, IEngine engine, CancellationToken stop)
    {
        Keep(backup);
        var changed = false;
        try
        {
            if (!await change() || Digest.OfFile(path) == Sha256) return false;
            await MustOpen(path, engine, stop);
            return changed = true;
        }
        finally { if (!changed) PutBack(backup); }
    }

    void PutBack(string backup)
    {
        try
        {
            if (File.Exists(path) && Digest.OfFile(path) == Sha256) File.Delete(backup);
            else File.Move(backup, path, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new EngineFailure("ORIGINAL_NOT_RESTORED", $"{e.Message}; the drawing as it was is {backup}");
        }
    }

    void Keep(string backup)
    {
        FileCopy.ByReading(path, backup);
        if (Digest.OfFile(backup) != Sha256) throw Kept($"its backup {backup} does not hold the same bytes");
    }

    static async Task MustOpen(string made, IEngine engine, CancellationToken stop)
    {
        var opened = await engine.Run(new Order(made, []), stop);
        if (!opened.Ok) throw Kept($"the new drawing cannot be opened: {(string?)opened.Body["error"]}");
    }

    public string? PutAside(string made)
    {
        if (!File.Exists(made)) return null;
        var aside = Path.Combine(folder, Path.GetFileName(made));
        File.Move(made, aside);
        return aside;
    }

    static EngineFailure Kept(string why) => new("ORIGINAL_NOT_REPLACED", $"the original drawing was left as it was: {why}");
}
