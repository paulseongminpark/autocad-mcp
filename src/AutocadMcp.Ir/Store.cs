using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using SQLitePCL;

namespace AutocadMcp.Ir;

public sealed partial class Store : IDisposable
{
    const int Format = 1;
    const int PublishAttempts = 40;

    static readonly JsonDocumentOptions Strict = new() { MaxDepth = 256, AllowDuplicateProperties = false };

    readonly sqlite3 db;
    readonly string file;
    readonly bool temporary;

    public JsonObject Report { get; }

    public string? Location => temporary ? null : file;

    Store(sqlite3 db, string file, JsonObject report, bool temporary)
    {
        this.db = db;
        this.file = file;
        this.temporary = temporary;
        Report = report;
        report["db_path"] = Location;
    }

    public void Dispose()
    {
        db.Dispose();
        if (temporary) File.Delete(file);
    }

    static string PathFor(string ir)
    {
        var beside = Path.ChangeExtension(ir, ".sqlite");
        return beside.Equals(ir, StringComparison.OrdinalIgnoreCase) || Foreign(beside) ? ir + ".sqlite" : beside;
    }

    static bool Foreign(string path)
    {
        if (!File.Exists(path)) return false;
        try
        {
            using var db = Sql.Open(path, raw.SQLITE_OPEN_READONLY);
            using var source = Sql.Prepare(db, "SELECT 1 FROM ir_source");
            return false;
        }
        catch (SqlFailure) { return true; }
    }

    public static Store Of(string ir)
    {
        var target = PathFor(ir);
        using (var stream = OpenShared(ir))
            if (Ready(target, Stamp(SHA256.HashData(stream))) is { } existing) return existing;
        var bytes = ReadShared(ir);
        var stamp = Stamp(SHA256.HashData(bytes));
        var made = $"{target}.{Guid.NewGuid():N}.tmp";
        try
        {
            for (var attempt = 1; attempt <= PublishAttempts && !Foreign(target); attempt++)
            {
                if (!File.Exists(made)) BuildFile(made, bytes, stamp);
                try { File.Move(made, target, true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Thread.Sleep(attempt * 3); }
                if (Ready(target, stamp) is { } published)
                {
                    File.Delete(made);
                    return published;
                }
            }
            if (!File.Exists(made)) BuildFile(made, bytes, stamp);
            return Ready(made, stamp, true) ?? throw new SqlFailure($"the store built for {ir} could not be opened");
        }
        catch
        {
            File.Delete(made);
            throw;
        }
    }

    static string Stamp(byte[] hash) => $"{Format}:{Convert.ToHexStringLower(hash)}";

    static FileStream OpenShared(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);

    static byte[] ReadShared(string path)
    {
        using var stream = OpenShared(path);
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    static void BuildFile(string path, byte[] bytes, string stamp)
    {
        var text = bytes.AsMemory(bytes.AsSpan().StartsWith("\uFEFF"u8) ? 3 : 0);
        using var document = JsonDocument.Parse(text, Strict);
        if (document.RootElement.ValueKind is not JsonValueKind.Object) throw new JsonException("the IR must be a JSON object");
        using var target = Sql.Open(path, raw.SQLITE_OPEN_READWRITE | raw.SQLITE_OPEN_CREATE);
        Build(target, document.RootElement, stamp);
    }

    static Store? Ready(string path, string stamp, bool temporary = false)
    {
        if (!File.Exists(path)) return null;
        sqlite3? db = null;
        try
        {
            db = Sql.Open(path, raw.SQLITE_OPEN_READONLY);
            JsonObject report;
            using (var source = Sql.Prepare(db, "SELECT stamp, report FROM ir_source"))
            {
                if (raw.sqlite3_step(source) != raw.SQLITE_ROW || raw.sqlite3_column_text(source, 0).utf8_to_string() != stamp)
                {
                    db.Dispose();
                    return null;
                }
                report = Json.ParseObject(raw.sqlite3_column_text(source, 1).utf8_to_string());
            }
            Restrict(db);
            return new Store(db, path, report, temporary);
        }
        catch (SqlFailure)
        {
            db?.Dispose();
            return null;
        }
    }
}
