using System.Text.Json.Nodes;
using SQLitePCL;

namespace AutocadMcp.Ir;

public sealed record QueryRows(JsonArray Columns, JsonArray Rows);

public sealed partial class Store
{
    public const int MaxValues = 2_000_000;
    const long MaxTextBytes = 128 << 20;
    const int MaxValueBytes = 64 << 20;

    static readonly string[] SchemaPragmas = ["table_info", "table_xinfo", "table_list", "index_list", "index_info", "index_xinfo"];
    static readonly delegate_authorizer Guard = Authorize;

    static void Restrict(sqlite3 db)
    {
        Sql.Run(db, "PRAGMA query_only=1");
        SqlFailure.Check(db, raw.sqlite3_db_config(db, raw.SQLITE_DBCONFIG_DEFENSIVE, 1, out _));
        raw.sqlite3_limit(db, raw.SQLITE_LIMIT_ATTACHED, 0);
        raw.sqlite3_limit(db, raw.SQLITE_LIMIT_LENGTH, MaxValueBytes);
        Sql.Run(db, "SELECT 1 FROM bbox_index LIMIT 0");
        SqlFailure.Check(db, raw.sqlite3_set_authorizer(db, Guard, null));
    }

    static int Authorize(object? state, int action, utf8z first, utf8z second, utf8z database, utf8z trigger) => action switch
    {
        raw.SQLITE_SELECT or raw.SQLITE_READ or raw.SQLITE_FUNCTION or raw.SQLITE_RECURSIVE => raw.SQLITE_OK,
        raw.SQLITE_PRAGMA when SchemaPragmas.Contains(first.utf8_to_string(), StringComparer.OrdinalIgnoreCase) => raw.SQLITE_OK,
        _ => raw.SQLITE_DENY
    };

    public QueryRows Query(string sql, IReadOnlyList<string> values, TimeSpan limit, CancellationToken stop)
    {
        SqlFailure.Check(db, raw.sqlite3_prepare_v2(db, sql, out var statement, out var rest));
        using var owned = statement;
        if (statement.IsInvalid) throw new SqlFailure("the SQL holds no statement");
        if (!string.IsNullOrWhiteSpace(rest))
        {
            var code = raw.sqlite3_prepare_v2(db, rest, out var another);
            using var extra = another;
            if (code != raw.SQLITE_OK || !another.IsInvalid) throw new SqlFailure("only one statement can run at a time");
        }
        for (var i = 0; i < values.Count; i++) SqlFailure.Check(db, raw.sqlite3_bind_text(statement, i + 1, values[i]));

        using var clock = CancellationTokenSource.CreateLinkedTokenSource(stop);
        clock.CancelAfter(limit);
        using var interrupt = clock.Token.Register(() => raw.sqlite3_interrupt(db));

        var width = raw.sqlite3_column_count(statement);
        var columns = new JsonArray();
        for (var i = 0; i < width; i++) columns.Add((JsonNode?)JsonValue.Create(raw.sqlite3_column_name(statement, i).utf8_to_string()));
        var rows = new JsonArray();
        long bytes = 0;
        while (true)
        {
            var code = clock.IsCancellationRequested ? raw.SQLITE_INTERRUPT : raw.sqlite3_step(statement);
            if (code == raw.SQLITE_DONE) return new QueryRows(columns, rows);
            if (code == raw.SQLITE_INTERRUPT)
            {
                stop.ThrowIfCancellationRequested();
                throw new SqlFailure($"the query ran longer than {limit.TotalSeconds:0.###} s and was stopped");
            }
            SqlFailure.Check(db, code);
            var row = new JsonArray();
            for (var i = 0; i < width; i++) row.Add(Cell(statement, i, ref bytes));
            rows.Add((JsonNode)row);
            if ((long)rows.Count * width > MaxValues || bytes > MaxTextBytes)
                throw new SqlFailure($"the result holds more than {MaxValues} values or {MaxTextBytes >> 20} MB of text; add LIMIT or select fewer columns");
        }
    }

    static JsonNode? Cell(sqlite3_stmt statement, int column, ref long bytes)
    {
        switch (raw.sqlite3_column_type(statement, column))
        {
            case raw.SQLITE_INTEGER:
                return JsonValue.Create(raw.sqlite3_column_int64(statement, column));
            case raw.SQLITE_FLOAT:
                var real = raw.sqlite3_column_double(statement, column);
                return double.IsFinite(real) ? JsonValue.Create(real) : JsonValue.Create(SortedJson.Float(real));
            case raw.SQLITE_TEXT:
                bytes += raw.sqlite3_column_bytes(statement, column);
                return JsonValue.Create(raw.sqlite3_column_text(statement, column).utf8_to_string());
            case raw.SQLITE_BLOB:
                var blob = raw.sqlite3_column_blob(statement, column);
                bytes += blob.Length;
                return JsonValue.Create(Convert.ToBase64String(blob));
            default:
                return null;
        }
    }
}
