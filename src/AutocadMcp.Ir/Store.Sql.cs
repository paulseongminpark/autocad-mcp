using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using SQLitePCL;

namespace AutocadMcp.Ir;

public sealed class SqlFailure(string message) : Exception(message)
{
    internal static void Check(sqlite3 db, int code)
    {
        if (code is not (raw.SQLITE_OK or raw.SQLITE_ROW or raw.SQLITE_DONE))
            throw new SqlFailure(raw.sqlite3_errmsg(db).utf8_to_string());
    }
}

static class Sql
{
    static Sql() => Batteries_V2.Init();

    public static sqlite3 Open(string path, int flags)
    {
        var code = raw.sqlite3_open_v2(path, out var db, flags, null);
        if (code == raw.SQLITE_OK) return db;
        var message = db.IsInvalid ? $"SQLite error {code}" : raw.sqlite3_errmsg(db).utf8_to_string();
        db.Dispose();
        throw new SqlFailure($"{message}: {path}");
    }

    public static void Run(sqlite3 db, string statements) => SqlFailure.Check(db, raw.sqlite3_exec(db, statements));

    public static sqlite3_stmt Prepare(sqlite3 db, string statement)
    {
        SqlFailure.Check(db, raw.sqlite3_prepare_v2(db, statement, out var prepared));
        return prepared;
    }
}

sealed class Insert : IDisposable
{
    readonly sqlite3 db;
    readonly sqlite3_stmt statement;
    int next;

    public int Count { get; private set; }

    public Insert(sqlite3 db, string table, string columns)
    {
        this.db = db;
        var marks = string.Join(',', columns.Split(',').Select(_ => "?"));
        statement = Sql.Prepare(db, $"INSERT INTO {table} ({columns}) VALUES ({marks})");
    }

    public Insert Null() => Bound(raw.sqlite3_bind_null(statement, ++next));

    public Insert Whole(long value) => Bound(raw.sqlite3_bind_int64(statement, ++next, value));

    public Insert Real(double? value) => value is { } number ? Bound(raw.sqlite3_bind_double(statement, ++next, number)) : Null();

    public Insert Utf8(ReadOnlySpan<byte> text) => Bound(raw.sqlite3_bind_text(statement, ++next, text.IsEmpty ? ""u8 : text));

    public Insert Text(string? text) => text is null ? Null() : text.Length == 0 ? Utf8(""u8) : Utf8(Encoding.UTF8.GetBytes(text));

    public Insert Value(JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Undefined or JsonValueKind.Null:
                return Null();
            case JsonValueKind.True or JsonValueKind.False:
                return Whole(value.ValueKind is JsonValueKind.True ? 1 : 0);
            case JsonValueKind.String:
                var token = JsonMarshal.GetRawUtf8Value(value);
                return token.Contains((byte)'\\') ? Text(value.GetString()) : Utf8(token[1..^1]);
            case JsonValueKind.Number:
                if (JsonMarshal.GetRawUtf8Value(value).IndexOfAny((byte)'.', (byte)'e', (byte)'E') >= 0) return Real(value.GetDouble());
                return value.TryGetInt64(out var whole) ? Whole(whole) : throw new SqlFailure($"integer too large for SQLite: {value.GetRawText()}");
            default:
                throw new SqlFailure($"a column cannot hold a JSON {value.ValueKind.ToString().ToLowerInvariant()}");
        }
    }

    public Insert Flag(JsonElement value) => Whole(Store.Truthy(value) ? 1 : 0);

    public Insert Point(JsonElement point) => Real(Store.Axis(point, 0)).Real(Store.Axis(point, 1)).Real(Store.Axis(point, 2));

    public Insert Sorted(JsonElement value, SortedJson json) =>
        value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ? Null() : Utf8(json.Of(value));

    public Insert Rest(JsonElement record, HashSet<string> mapped, SortedJson json)
    {
        var extra = record.EnumerateObject().Where(m => !mapped.Contains(m.Name)).ToList();
        return extra.Count == 0 ? Null() : Utf8(json.Of(extra));
    }

    public void Done()
    {
        SqlFailure.Check(db, raw.sqlite3_step(statement));
        raw.sqlite3_reset(statement);
        next = 0;
        Count++;
    }

    public void Dispose() => statement.Dispose();

    Insert Bound(int code)
    {
        SqlFailure.Check(db, code);
        return this;
    }
}
