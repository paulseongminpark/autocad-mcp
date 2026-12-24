using System.Text;
using AutocadMcp.Ir;

namespace AutocadMcp.Host;

public sealed class Original
{
    static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    readonly string path, folder;

    public string Sha256 { get; private set; }

    public string? Aside { get; private set; }

    public Answer? Opened { get; private set; }

    public Original(string path, string folder)
    {
        (this.path, this.folder) = (Path.GetFullPath(path), folder);
        try { using var alone = new FileStream(this.path, FileMode.Open, FileAccess.ReadWrite, FileShare.None); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new EngineFailure("ORIGINAL_NOT_WRITABLE", e.Message); }
        Sha256 = Digest.OfFile(this.path);
    }

    public static string? Unreadable(string drawing)
    {
        try
        {
            using var file = new FileStream(drawing, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return $"Input DWG cannot be read: {e.Message}"; }
    }

    public static string Extension(string drawing) => Path.GetExtension(drawing).Equals(".dxf", StringComparison.OrdinalIgnoreCase) ? ".dxf" : ".dwg";

    public string Beside() => Next($"~{Guid.NewGuid().ToString("N")[..8]}{Extension(path)}");

    string Backup() => Next($"{Path.GetFileNameWithoutExtension(path)}.{DateTime.Now:yyyyMMdd_HHmmss_fff}.bak");

    string Next(string name) => Path.Combine(Path.GetDirectoryName(path)!, name);

    public async Task<string> Replace(string made, IEngine engine, CancellationToken stop)
    {
        var backup = Backup();
        await MustOpen(made, engine, stop);
        using var turn = new Turn(path);
        try
        {
            if (Digest.OfFile(path) != Sha256) throw Changed();
            Swap(made, backup);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw Kept(e.Message); }
        if (Unchanged(backup) != false) return backup;
        Return(backup, made);
        throw Changed();

        static EngineFailure Changed() => Kept("it changed while the new drawing was made");
    }

    bool? Unchanged(string file)
    {
        try { return Digest.OfFile(file) == Sha256; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public async Task<string?> ChangeInPlace(Func<Action, Task<bool>> change, IEngine engine, CancellationToken stop)
    {
        var backup = Backup();
        string? kept = null;
        using var turn = new Turn(path);
        try
        {
            if (!await change(() => Keep(backup)) || Digest.OfFile(path) == Sha256) return null;
            await MustOpen(path, engine, stop);
            return kept = backup;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw Kept(e.Message); }
        finally { if (kept is null) PutBack(backup); }
    }

    public string PutAside(string made, string name)
    {
        try
        {
            var aside = Path.Combine(folder, name);
            File.Move(made, aside);
            return aside;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return made; }
    }

    public void PutAside(string made)
    {
        if (File.Exists(made)) Aside = PutAside(made, $"{Path.GetFileNameWithoutExtension(path)}.{Path.GetFileName(made).TrimStart('~')}");
    }

    void Keep(string backup)
    {
        try
        {
            Sha256 = Digest.OfFile(path);
            FileCopy.ByReading(path, backup);
            if (Digest.OfFile(backup) != Sha256) throw Kept($"its backup {backup} does not hold the same bytes");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw Kept($"no backup could be made: {e.Message}"); }
    }

    void PutBack(string backup)
    {
        if (!File.Exists(backup)) return;
        if (Unchanged(path) == true)
        {
            try { File.Delete(backup); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return;
        }
        var left = Beside();
        Return(backup, left);
        PutAside(left);
    }

    void Return(string backup, string left)
    {
        try
        {
            if (File.Exists(path)) Swap(backup, left);
            else File.Move(backup, path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new EngineFailure("ORIGINAL_NOT_RESTORED", $"{e.Message}; the drawing as it was is {backup}");
        }
    }

    void Swap(string next, string before)
    {
        try { File.Replace(next, path, before, true); }
        catch (IOException) when (File.Exists(next) && File.Exists(path))
        {
            FileCopy.ByReading(path, before);
            try { File.Move(next, path, true); }
            catch { if (File.Exists(path)) File.Delete(before); throw; }
        }
        catch (IOException) when (File.Exists(before) && !File.Exists(path))
        {
            File.Move(before, path);
            throw;
        }
    }

    async Task MustOpen(string made, IEngine engine, CancellationToken stop)
    {
        Opened = await engine.Run(new Order(made, []), stop);
        if (!Opened.Ok) throw Kept($"the new drawing cannot be opened: {(string?)Opened.Body["error"]}");
    }

    static EngineFailure Kept(string why) => new("ORIGINAL_NOT_REPLACED", $"the original drawing was left as it was: {why}");

    sealed class Turn : IDisposable
    {
        readonly Semaphore one;

        public Turn(string path)
        {
            one = new(1, 1, $"autocad-mcp.original.{Digest.Of(Encoding.UTF8.GetBytes(path.ToUpperInvariant()))}");
            if (one.WaitOne(Patience)) return;
            one.Dispose();
            throw new EngineFailure("ORIGINAL_NOT_WRITABLE", $"another job is changing {path}");
        }

        public void Dispose()
        {
            one.Release();
            one.Dispose();
        }
    }
}
