using System.Text.Json.Nodes;
using AutocadMcp.Host;

namespace AutocadMcp.Tests;

public sealed class RouterBatchTests
{
    readonly RouterBench bench = new();

    Task<JsonObject> Read(string list, params string[] more) =>
        bench.Read(["-InputPath", bench.Drawing(), "-OpListPath", bench.Write("ops.json", list), .. more]);

    static string[] Column(JsonObject told, string name) => [.. told["results"]!.AsArray().Select(r => r![name]!.ToString())];

    [Theory]
    [InlineData("""["inspect.layers","","inspect.blocks"]""", "1 3")]
    [InlineData("""[{"operation":"inspect.layers"},"inspect.blocks"]""", "1 2")]
    [InlineData("\"inspect.layers\"", "1")]
    public async Task Every_shape_of_list_runs_each_operation_once(string list, string places)
    {
        var told = await Read(list);
        Assert.Equal("PASS", (string)told["status"]!);
        Assert.Equal(places, string.Join(' ', Column(told, "index")));
        Assert.Equal("inspect.layers", Column(told, "operation")[0]);
        Assert.All(Column(told, "status"), s => Assert.Equal("ok", s));
        Assert.All(Column(told, "engine"), e => Assert.Equal("native_objectarx", e));
        Assert.Equal(Path.Combine((string)told["run_out"]!, "results", "001_inspect.layers.json"), Column(told, "result_file")[0]);
        Assert.All(Column(told, "result_file"), file => Assert.True(File.Exists(file)));
    }

    [Fact]
    public async Task Args_reach_the_operation()
    {
        await Read("""[{"operation":"inspect.layers","args":{"name":"벽"}}]""");
        Assert.Equal("벽", (string)bench.Orders[0].Steps[0].Args!["name"]!);
    }

    [Fact]
    public async Task An_entry_that_names_no_operation_gets_a_row_of_its_own()
    {
        var told = await Read("""[{"op":"inspect.layers"},"inspect.blocks",5]""");
        Assert.Equal(["{\"op\":\"inspect.layers\"}", "inspect.blocks", "5"], Column(told, "operation"));
    }

    [Fact]
    public async Task A_result_of_an_earlier_run_is_not_counted()
    {
        var into = Path.Combine(bench.Folder, "again");
        Assert.Equal("PASS", (string)(await Read("""["inspect.layers"]""", "-Out", into))["status"]!);
        bench.Instead = _ => throw new EngineFailure("TIMEOUT", "too long");
        Assert.Equal(["no_result"], Column(await Read("""["inspect.layers"]""", "-Out", into), "status"));
    }

    [Fact]
    public async Task Many_reads_are_spread_and_come_back_in_order()
    {
        var told = await Read($"[{string.Join(',', Enumerable.Repeat("\"inspect.layers\"", 40).Append("\"inspect.view\""))}]");
        Assert.Equal(Enumerable.Range(1, 41).Select(i => $"{i}"), Column(told, "index"));
        Assert.Equal(4, bench.Orders.Count);
        Assert.Single(bench.Orders, o => o.AsDocument && o.Steps.Count == 1);
    }

    [Fact]
    public async Task An_error_is_counted_by_its_code_and_is_not_a_pass()
    {
        bench.Does = step => step.Operation == "inspect.blocks" ? RouterBench.Error("OPERATION_NOT_IMPLEMENTED", "no") : new() { ["result"] = 1, ["status"] = "ok" };
        var told = await Read("""["inspect.layers","inspect.blocks"]""");
        Assert.Equal(("COMPLETED_WITH_ERRORS", 0), ((string)told["status"]!, (int)told["no_result"]!));
        Assert.Equal((1, 1), ((int)told["bucket_counts"]!["ok"]!, (int)told["bucket_counts"]!["error:OPERATION_NOT_IMPLEMENTED"]!));
    }

    [Fact]
    public async Task A_dead_console_costs_only_the_operation_that_killed_it()
    {
        bench.Instead = order =>
        {
            var bad = order.Steps.ToList().FindIndex(s => s.Operation == "inspect.blocks");
            if (bad < 0) return null;
            bench.Work(order with { Steps = [.. order.Steps.Take(bad)] });
            File.WriteAllText(order.Steps[bad].Answer!, "{\"schema\":");
            throw new EngineFailure("CONSOLE_DIED", "gone");
        };
        var told = await Read("""["inspect.layers","inspect.blocks","inspect.layers"]""");
        Assert.Equal(("PARTIAL", -3), ((string)told["status"]!, (int)told["engine_exit_code"]!));
        Assert.Equal(["ok", "no_result", "ok"], Column(told, "status"));
        Assert.Equal("CONSOLE_DIED", Column(told, "error_code")[1]);
    }

    [Fact]
    public async Task Running_out_of_time_leaves_the_rest_without_a_result()
    {
        bench.Instead = _ => throw new EngineFailure("TIMEOUT", "too long");
        var told = await Read("""["inspect.layers","inspect.blocks"]""", "-BatchTimeoutMs", "1500");
        Assert.Equal(("PARTIAL", -2, 2), ((string)told["status"]!, (int)told["engine_exit_code"]!, (int)told["no_result"]!));
        Assert.InRange(bench.Orders[0].Limit, TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(1500));
    }

    [Theory]
    [InlineData("[]", "op list is empty: ")]
    [InlineData("[\"\",null]", "op list is empty: ")]
    [InlineData("[\"a\"", "op list is not valid JSON: ")]
    public async Task A_list_with_nothing_to_run_is_an_error(string list, string detail)
    {
        var told = await Read(list);
        Assert.Equal("ERROR", (string)told["status"]!);
        Assert.StartsWith(detail, (string)told["detail"]!);
    }

    [Fact]
    public async Task What_a_batch_needs_is_named()
    {
        Assert.Equal("run-native-batch requires -InputPath <existing.dwg>.", (string)(await bench.Read())["detail"]!);
        Assert.Equal("run-native-batch requires -OpListPath <ops.json> (JSON array of op ids). Got: 'x'", (string)(await bench.Read("-InputPath", bench.Drawing(), "-OpListPath", "x"))["detail"]!);
        Assert.StartsWith("run-native-write-batch requires -InputPath <staged.dwg>", (string)(await bench.Commit())["detail"]!);
        Assert.StartsWith("run-native-write-batch requires -JobListPath <jobs.json>", (string)(await bench.Commit("-InputPath", bench.Drawing()))["detail"]!);
        Assert.StartsWith("job_file missing on disk: 'gone' (index 7)", (string)(await Write("""[{"index":7,"job_file":"gone","result_file":"r"}]"""))["detail"]!);
        var job = bench.Write("j.json", """{"operation":"write.line"}""").Replace('\\', '/');
        Assert.Equal("result_file not set for job index 1", (string)(await Write($$"""[{"index":1,"job_file":"{{job}}"}]"""))["detail"]!);
        var drawing = bench.Drawing();
        using var kept = new FileStream(drawing, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.StartsWith("Input DWG cannot be read: ", (string)(await bench.Read("-InputPath", drawing, "-OpListPath", bench.Write("ops.json", """["inspect.layers"]""")))["detail"]!);
    }

    [Theory]
    [InlineData("other.dwg", "AC1032")]
    [InlineData("list.txt", "one\ntwo")]
    [InlineData("j1.json", null)]
    [InlineData("jobs.json", null)]
    [InlineData("도면.dwg", null)]
    public async Task A_result_never_takes_the_place_of_another_file(string name, string? content)
    {
        var there = Path.Combine(bench.Folder, name);
        if (content is not null) bench.Write(name, content);
        var told = await Write(Jobs(1).Replace("r1.json", name));
        Assert.Equal("ERROR", (string)told["status"]!);
        Assert.StartsWith("result_file is a file that is not the result of a job: ", (string)told["detail"]!);
        Assert.True(new FileInfo(there).Length > 0);
        if (content is not null) Assert.Equal(content, File.ReadAllText(there));
        Assert.Empty(bench.Orders);
    }

    [Fact]
    public async Task A_result_may_take_the_place_of_an_earlier_one()
    {
        bench.Write("r1.json", """{"status":"error"}""");
        bench.Write("r2.json", "");
        Assert.Equal("PASS", (string)(await Write(Jobs(2)))["status"]!);
        Assert.Contains("write.line", File.ReadAllText(Path.Combine(bench.Folder, "r1.json")));
    }

    Task<JsonObject> Write(string list) => bench.Commit("-InputPath", bench.Drawing(), "-JobListPath", bench.Write("jobs.json", list), "-Out", Path.Combine(bench.Folder, "o"));

    string Jobs(int count) => new JsonArray([.. Enumerable.Range(1, count).Select(i => new JsonObject
    {
        ["index"] = i,
        ["operation"] = "write.line",
        ["job_file"] = bench.Write($"j{i}.json", $$$"""{"operation":"write.line","args":{"n":{{{i}}}}}"""),
        ["result_file"] = Path.Combine(bench.Folder, $"r{i}.json")
    })]).ToJsonString();

    [Fact]
    public async Task Writes_are_saved_together_into_the_staged_drawing()
    {
        var told = await Write(Jobs(2));
        Assert.Equal(("PASS", 2, true, 0), ((string)told["status"]!, (int)told["ops_ok"]!, (bool)told["qsave_done"]!, (int)told["engine_exit_code"]!));
        Assert.Equal("original+write.line+write.line", File.ReadAllText(Path.Combine(bench.Folder, "도면.dwg")));
        Assert.Equal("original", File.ReadAllText((string)told["before_dwg"]!));
        Assert.True(File.Exists(Column(told, "result_file")[1]));
        Assert.Equal(told.ToJsonString(), AutocadMcp.Ir.Json.ReadObject(Path.Combine(bench.Folder, "o", "write_batch_result.json")).ToJsonString());
    }

    [Fact]
    public async Task What_let_go_and_what_was_missing_while_the_batch_ran_is_named()
    {
        bench.Instead = order =>
        {
            var answer = bench.Work(order);
            if (order.SaveAs is null) return answer;
            answer.Body["associations_lost"] = new JsonArray("2E4");
            answer.Body["steps"]![1]!["warnings"] = new JsonArray("NOLT");
            return answer;
        };
        var told = await Write(Jobs(2));
        Assert.Equal("""["2E4"]""", told["associations_lost"]!.ToJsonString());
        Assert.Equal([null, """["NOLT"]"""], told["results"]!.AsArray().Select(row => row!["warnings"]?.ToJsonString()));
    }

    [Fact]
    public async Task A_batch_that_was_done_again_says_so_once()
    {
        bench.Instead = order => bench.Work(order).Warn(Answer.Restarted);
        foreach (var told in new[] { await Write(Jobs(2)), await Read(new JsonArray([.. Enumerable.Repeat(0, 40).Select(_ => (JsonNode)"inspect.layers")]).ToJsonString()) })
        {
            Assert.Equal($"[\"{Answer.Restarted}\"]", told["warnings"]?.ToJsonString());
            Assert.All(told["results"]!.AsArray(), row => Assert.Null(row!["warnings"]));
        }
        bench.Instead = order => order.Steps.Count == 0 ? bench.Work(order).Warn(Answer.Restarted) : bench.Work(order);
        Assert.Equal($"[\"{Answer.Restarted}\"]", (await Write(Jobs(2)))["warnings"]?.ToJsonString());
    }

    [Fact]
    public async Task A_batch_that_failed_says_that_it_was_done_again()
    {
        bench.Does = _ => RouterBench.Error("INVALID_ARGUMENT", "n");
        bench.Instead = order => bench.Work(order).Warn(Answer.Restarted);
        foreach (var told in new[] { await Write(Jobs(2)), await Read("[\"inspect.layers\"]") })
            Assert.Equal((false, $"[\"{Answer.Restarted}\"]"), (Column(told, "status").Contains("ok"), told["warnings"]?.ToJsonString()));
    }

    [Fact]
    public async Task One_failed_write_saves_nothing()
    {
        bench.Does = step => (int)step.Args!["args"]!["n"]! == 2 ? RouterBench.Error("INVALID_ARGUMENT", "n") : new() { ["result"] = 1, ["status"] = "ok" };
        var told = await Write(Jobs(3));
        Assert.Equal(("PARTIAL", 1, false, 1), ((string)told["status"]!, (int)told["ops_ok"]!, (bool)told["qsave_done"]!, (int)told["no_result"]!));
        Assert.Equal(["ok", "error", "no_result"], Column(told, "status"));
        Assert.Equal("original", File.ReadAllText(Path.Combine(bench.Folder, "도면.dwg")));
        Assert.Single(Directory.GetFiles(bench.Folder, "*.dwg"));
    }

    [Fact]
    public async Task A_write_batch_whose_console_dies_saves_nothing()
    {
        bench.Instead = _ => throw new EngineFailure("CONSOLE_DIED", "gone");
        var told = await Write(Jobs(2));
        Assert.Equal(("FAILED", "CONSOLE_DIED", false), ((string)told["status"]!, (string)told["error_code"]!, (bool)told["qsave_done"]!));
        Assert.Equal("original", File.ReadAllText(Path.Combine(bench.Folder, "도면.dwg")));
    }
}
