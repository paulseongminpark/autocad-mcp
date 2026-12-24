using System.Text.Json;
using System.Text.Json.Nodes;
using AutocadMcp.Ir;
using Microsoft.Data.Sqlite;

namespace AutocadMcp.Tests;

public class StoreTests
{
    static Task<JsonObject> Query(string ir, string sql) => StoreData.Call("cad.query_entities", new JsonObject { ["ir"] = ir, ["sql"] = sql });

    static async Task<long> Entities(string ir) => (long)(await Query(ir, "select count(*) from entities"))["rows"]![0]![0]!;

    static bool Same(JsonNode? a, JsonNode? b) =>
        a?.GetValueKind() is JsonValueKind.Number && b?.GetValueKind() is JsonValueKind.Number
            ? double.Parse(a.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture) == double.Parse(b.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture)
            : JsonNode.DeepEquals(a, b);

    [Theory]
    [InlineData("ir")]
    [InlineData("ir_listed")]
    public async Task Every_table_holds_the_rows_the_python_store_held(string name)
    {
        var work = new Workspace();
        var ir = work.Copy(name + ".json");
        var python = StoreData.Read(name + "_python.json");
        foreach (var (table, expected) in (JsonObject)python["tables"]!)
        {
            var found = await Query(ir, (string)expected!["sql"]!);
            Assert.Equal("ok", (string?)found["status"]);
            var want = (JsonArray)expected["rows"]!;
            var got = (JsonArray)found["rows"]!;
            Assert.True(want.Count == got.Count, $"{table}: {want.Count} rows expected, {got.Count} found");
            for (var row = 0; row < want.Count; row++)
                Assert.True(((JsonArray)want[row]!).Zip((JsonArray)got[row]!).All(pair => Same(pair.First, pair.Second)),
                    $"{table} row {row}\nwant {want[row]!.ToJsonString()}\ngot  {got[row]!.ToJsonString()}");
        }
        var store = (JsonObject)(await Query(ir, "select 1"))["store"]!;
        Assert.True(store.Remove("db_path"));
        Assert.True(JsonNode.DeepEquals(python["store"], store), store.ToJsonString());
    }

    [Fact]
    public async Task A_query_answers_with_columns_rows_and_the_store_beside_the_ir()
    {
        var work = new Workspace();
        var ir = work.Copy("ir.json", "dwg_graph_ir.json");
        var found = await StoreData.Call("cad.query_entities", new JsonObject { ["ir_path"] = ir, ["sql"] = "select handle, layer from entities order by handle limit 2" });
        Assert.Equal("autocad_mcp.cadctl.query.v1", (string?)found["schema"]);
        Assert.Equal("ok", (string?)found["status"]);
        Assert.Equal("""["handle","layer"]""", found["columns"]!.ToJsonString());
        Assert.Equal("""[["2A7","0"],["2A8","A-WALL"]]""", found["rows"]!.ToJsonString());
        Assert.Equal(2, (int)found["row_count"]!);
        Assert.Equal(work.At("dwg_graph_ir.sqlite"), (string?)found["db_path"]);
    }

    [Fact]
    public async Task The_store_is_reused_until_the_ir_changes()
    {
        var work = new Workspace();
        var ir = work.Copy("ir.json");
        Assert.Equal(5, await Entities(ir));
        var built = File.GetLastWriteTimeUtc(work.At("ir.sqlite"));
        File.SetLastWriteTimeUtc(ir, DateTime.UtcNow.AddMinutes(1));
        Assert.Equal(5, await Entities(ir));
        Assert.Equal(built, File.GetLastWriteTimeUtc(work.At("ir.sqlite")));

        work.Edit("ir.json", d => ((JsonArray)d["entities"]!).Add((JsonNode)new JsonObject { ["handle"] = "NEW" }));
        Assert.Equal(6, await Entities(ir));
        Assert.Equal(["ir.json", "ir.sqlite"], work.Files());
    }

    [Fact]
    public async Task Queries_that_build_the_same_store_at_once_all_answer()
    {
        var work = new Workspace();
        var ir = work.Copy("ir.json");
        var counts = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => Entities(ir)));
        Assert.All(counts, n => Assert.Equal(5, n));
        Assert.Equal(["ir.json", "ir.sqlite"], work.Files());
    }

    [Fact]
    public async Task A_store_another_program_holds_open_never_gives_old_rows()
    {
        var work = new Workspace();
        var ir = work.Copy("ir.json");
        Assert.Equal(5, await Entities(ir));
        using (var holder = new SqliteConnection($"Data Source={work.At("ir.sqlite")};Pooling=False"))
        {
            holder.Open();
            work.Edit("ir.json", d => ((JsonArray)d["entities"]!).Clear());
            var found = await Query(ir, "select count(*) from entities");
            Assert.Equal(0, (long)found["rows"]![0]![0]!);
            Assert.Null((string?)found["db_path"]);
        }
        Assert.Equal(["ir.json", "ir.sqlite"], work.Files());
    }

    [Fact]
    public async Task A_file_of_someone_else_is_left_as_it_is()
    {
        var work = new Workspace();
        var ir = work.Copy("ir.json");
        using (var mine = new SqliteConnection($"Data Source={work.At("ir.sqlite")};Pooling=False"))
        {
            mine.Open();
            using var command = mine.CreateCommand();
            command.CommandText = "create table takeoff (area real); insert into takeoff values (12.5)";
            command.ExecuteNonQuery();
        }
        var before = File.ReadAllBytes(work.At("ir.sqlite"));
        Assert.Equal(5, await Entities(ir));
        Assert.Equal(["ir.json", "ir.json.sqlite", "ir.sqlite"], work.Files());

        work.Write("ir.json.sqlite", "a text file");
        Assert.Equal(5, await Entities(ir));
        Assert.Equal("a text file", File.ReadAllText(work.At("ir.json.sqlite")));
        Assert.Equal(before, File.ReadAllBytes(work.At("ir.sqlite")));
        Assert.Equal(["ir.json", "ir.json.sqlite", "ir.sqlite"], work.Files());
    }

    [Theory]
    [InlineData("delete from entities")]
    [InlineData("update layers set off = 1")]
    [InlineData("insert into bbox_index values (9, 0, 0, 0, 0)")]
    [InlineData("drop table entities")]
    [InlineData("create temp table t(x)")]
    [InlineData("attach database 'other.sqlite' as other")]
    [InlineData("attach database ':memory:' as other")]
    [InlineData("detach database main")]
    [InlineData("vacuum")]
    [InlineData("vacuum into 'copy.sqlite'")]
    [InlineData("pragma query_only = 0")]
    [InlineData("pragma journal_mode = wal")]
    [InlineData("begin immediate")]
    [InlineData("select load_extension('anything')")]
    [InlineData("select 1; delete from entities")]
    [InlineData("select 1; select 2")]
    [InlineData("-- nothing to run")]
    [InlineData("nonsense")]
    [InlineData("select zeroblob(2000000000)")]
    public async Task Anything_but_one_read_is_refused_and_changes_nothing(string sql)
    {
        var work = new Workspace();
        var ir = work.Copy("ir.json");
        await Query(ir, "select 1");
        var before = File.ReadAllBytes(work.At("ir.sqlite"));
        var found = await Query(ir, sql);
        Assert.Equal("error", (string?)found["status"]);
        Assert.NotEmpty((string)found["reason"]!);
        Assert.Null(found["rows"]);
        Assert.Equal(before, File.ReadAllBytes(work.At("ir.sqlite")));
        Assert.Equal(["ir.json", "ir.sqlite"], work.Files());
        Assert.False(File.Exists("copy.sqlite"));
        Assert.False(File.Exists("other.sqlite"));
    }

    [Theory]
    [InlineData("pragma table_info(layers)", 7)]
    [InlineData("select name from pragma_table_info('entities')", 12)]
    [InlineData("select e.handle from bbox_index b join bbox_index_map m on m.id = b.id join entities e on e.handle = m.handle where b.maxx >= 9", 1)]
    [InlineData("select 1; -- trailing comment", 1)]
    public async Task Reads_of_the_schema_and_the_spatial_index_are_allowed(string sql, int rows)
    {
        var work = new Workspace();
        var found = await Query(work.Copy("ir.json"), sql);
        Assert.Equal("ok", (string?)found["status"]);
        Assert.Equal(rows, (int)found["row_count"]!);
    }

    [Theory]
    [InlineData("with recursive c(x) as (select 1 union all select x + 1 from c) select count(*) from c")]
    [InlineData("with recursive c(x) as (select 1 union all select x + 1 from c) select x from c where x < 0")]
    public void A_query_that_never_ends_is_stopped(string sql)
    {
        var work = new Workspace();
        using var store = Store.Of(work.Copy("ir.json"));
        var failure = Assert.Throws<SqlFailure>(() => store.Query(sql, [], TimeSpan.FromMilliseconds(300), TestContext.Current.CancellationToken));
        Assert.Contains("stopped", failure.Message);
        Assert.Single(store.Query("select 1", [], TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken).Rows);
    }

    [Fact]
    public async Task A_result_too_large_is_an_error_not_a_cut_answer()
    {
        var work = new Workspace();
        var found = await Query(work.Copy("ir.json"), "with recursive c(x) as (select 1 union all select x + 1 from c) select x from c");
        Assert.Equal("error", (string?)found["status"]);
        Assert.Contains("LIMIT", (string)found["reason"]!);
    }

    [Theory]
    [InlineData(null, "blocked")]
    [InlineData("{ not json", "error")]
    [InlineData("[1, 2]", "error")]
    public async Task An_ir_that_cannot_be_read_is_never_ok(string? content, string status)
    {
        var work = new Workspace();
        if (content is not null) work.Write("ir.json", content);
        var ir = work.At("ir.json");
        Assert.Equal(status, (string?)(await Query(ir, "select 1"))["status"]);
        Assert.Equal(status, (string?)(await StoreData.Call("cad.get_entity", new JsonObject { ["ir"] = ir, ["handle"] = "2A7" }))["status"]);
        Assert.False(File.Exists(work.At("ir.sqlite")));
    }

    [Fact]
    public async Task An_entity_is_answered_by_its_handle()
    {
        var work = new Workspace();
        var found = await StoreData.Call("cad.get_entity", new JsonObject { ["ir"] = work.Copy("ir.json"), ["handle"] = "2A7" });
        Assert.Equal("autocad_mcp.cadctl.get_entity.v1", (string?)found["schema"]);
        Assert.Equal("ok", (string?)found["status"]);
        Assert.Equal("2A7", (string?)found["handle"]);
        Assert.Equal(1, (int)found["row_count"]!);
        Assert.Equal("LINE", (string?)found["rows"]![0]![2]);
        Assert.Equal("geometry_json", (string?)found["columns"]![11]);
        Assert.Equal(5, (int)found["store"]!["row_counts"]!["entities"]!);
    }

    [Theory]
    [InlineData("FFFFFF")]
    [InlineData("2A7' or '1'='1")]
    public async Task A_handle_that_is_not_there_is_not_found(string handle)
    {
        var work = new Workspace();
        var found = await StoreData.Call("cad.get_entity", new JsonObject { ["ir"] = work.Copy("ir.json"), ["handle"] = handle });
        Assert.Equal("not_found", (string?)found["status"]);
        Assert.Equal(0, (int)found["row_count"]!);
        Assert.Equal("[]", found["rows"]!.ToJsonString());
    }

    [Theory]
    [InlineData("cad.query_entities", "missing required args: ir, sql")]
    [InlineData("cad.get_entity", "missing required args: ir, handle")]
    public async Task Missing_arguments_are_named(string tool, string message) => Assert.Equal(message, await StoreData.Refused(tool, []));
}
