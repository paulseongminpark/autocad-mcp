using System.Text.Json.Nodes;
using AutocadMcp.Host;

namespace AutocadMcp.Tests;

public sealed class OperatingTests
{
    readonly ShimHome box = new();

    async Task<JsonObject> Run(string id, JsonObject? args = null, string? mode = null, string? drawing = "blank.dwg")
    {
        box.Write("blank.dwg", "");
        var given = new JsonObject { ["op_id"] = id, ["args"] = args, ["write_mode"] = mode, ["dwg"] = drawing is null ? null : Path.Combine(box.Root, drawing) };
        foreach (var name in given.Where(p => p.Value is null).Select(p => p.Key).ToArray()) given.Remove(name);
        return await box.Call("cad.run_operation", given);
    }

    [Theory]
    [InlineData("no.such", "not_found", "not in the operation registry")]
    [InlineData("live.zoom", "blocked", "needs a window")]
    [InlineData("query.entities", "blocked", "is the tool cad.query_entities")]
    [InlineData("run.batch", "blocked", "is the script lab/batch.py")]
    public async Task An_operation_that_cannot_run_here_says_why(string id, string status, string reason)
    {
        box.Registry(
            """{"id":"live.zoom","family":"live","status":"blocked","summary":"Zoom.","reason":"needs a window","write_mode":"read","needs":"window"}""",
            """{"id":"query.entities","family":"query","status":"implemented","summary":"Query.","write_mode":"read","tool":"cad.query_entities"}""",
            """{"id":"run.batch","family":"run","status":"implemented","summary":"Many.","write_mode":"read","script":"lab/batch.py"}""");
        var answer = await Run(id);
        Assert.Equal((status, false), ((string)answer["status"]!, (bool)answer["executed"]!));
        Assert.Contains(reason, (string)answer["reason"]!);
    }

    [Theory]
    [InlineData("write_original", "never permitted")]
    [InlineData("original", "never permitted")]
    [InlineData("read", "not one of write_copy")]
    public async Task A_write_mode_the_operation_does_not_have_is_refused(string mode, string reason)
    {
        var answer = await Run("modify.move", mode: mode);
        Assert.Equal("blocked", (string)answer["status"]!);
        Assert.Contains(reason, (string)answer["reason"]!);
    }

    [Theory]
    [InlineData(null, "dwg is required")]
    [InlineData("gone.dwg", "not found")]
    public async Task Without_a_drawing_nothing_starts(string? drawing, string reason)
    {
        var answer = await Run("inspect.layers", drawing: drawing);
        Assert.Equal("blocked", (string)answer["status"]!);
        Assert.Contains(reason, (string)answer["reason"]!);
        Assert.All((string[])["result", "result_ref", "staged_result", "original_sha256_before", "original_sha256_after", "original_unchanged"], name => Assert.True(answer.ContainsKey(name) && answer[name] is null, name));
    }

    [Fact]
    public async Task The_arguments_cannot_name_another_operation()
    {
        var answer = await Run("inspect.layers", new() { ["operation"] = "modify.move" });
        Assert.Equal("blocked", (string)answer["status"]!);
        Assert.Contains("must not contain 'operation'", (string)answer["reason"]!);
    }

    [Fact]
    public async Task Every_run_into_a_folder_keeps_its_own_result()
    {
        var bench = new RouterBench();
        var given = new JsonObject { ["op_id"] = "inspect.layers", ["dwg"] = bench.Drawing(), ["out"] = Path.Combine(bench.Folder, "out") };
        var told = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => bench.Call("cad.run_operation", (JsonObject)given.DeepClone())));
        Assert.All(told, t => Assert.Equal(("ok", "inspect.layers"), ((string)t["status"]!, (string)t["result"]!["did"]!)));
        Assert.Equal(8, told.Select(t => (string)t["result_ref"]!).Distinct().Count(File.Exists));
    }

    [Fact]
    public async Task Work_that_was_done_again_says_so()
    {
        var bench = new RouterBench();
        bench.Instead = order => bench.Work(order).Warn(Answer.Restarted);
        var told = await bench.Call("cad.run_operation", new() { ["op_id"] = "inspect.layers", ["dwg"] = bench.Drawing(), ["out"] = Path.Combine(bench.Folder, "out") });
        Assert.Equal(("ok", $"[\"{Answer.Restarted}\"]"), ((string)told["status"]!, told["warnings"]?.ToJsonString()));
    }

    [Fact]
    public async Task A_drawing_that_cannot_be_read_has_no_result()
    {
        var bench = new RouterBench { Instead = _ => new(new() { ["status"] = "error", ["error_code"] = "BadDwgHeader", ["error"] = "not a drawing" }, "fake", 1) };
        var told = await bench.Call("cad.run_operation", new() { ["op_id"] = "inspect.layers", ["dwg"] = bench.Drawing(), ["out"] = Path.Combine(bench.Folder, "out") });
        Assert.Equal(("error", "BadDwgHeader", false), ((string)told["status"]!, (string)told["error_code"]!, (bool)told["executed"]!));
        Assert.Equal((null, null), (told["result"], told["result_ref"]));
        Assert.Empty(Directory.GetFiles(Path.Combine(bench.Folder, "out")));
    }

    [Fact]
    public async Task A_copy_made_by_a_read_goes_only_to_a_new_file()
    {
        box.Registry("""{"id":"transform.database.wblock","family":"database","status":"implemented","summary":"Copy.","write_mode":"read"}""");
        var answer = await Run("transform.database.wblock", new() { ["out"] = Path.Combine(box.Root, "blank.dwg"), ["overwrite"] = true });
        Assert.StartsWith("AUTHORIZED_OUTPUT_ALREADY_EXISTS", (string)answer["reason"]!);
    }

    [Theory]
    [InlineData(null, "AUTHORIZED_OUTPUT_PATH_MISSING")]
    [InlineData("new.dwg", "AUTHORIZED_OUTPUT_PATH_NOT_ABSOLUTE")]
    [InlineData("{root}/blank.dwg", "AUTHORIZED_OUTPUT_ALREADY_EXISTS")]
    [InlineData("{root}/no/such/new.dwg", "AUTHORIZED_OUTPUT_PARENT_INVALID")]
    public async Task An_export_goes_only_to_a_new_file_named_in_full(string? path, string code)
    {
        box.Registry("""{"id":"transform.database.save_as","family":"database","status":"implemented","summary":"Save.","write_mode":"write_copy"}""");
        var answer = await Run("transform.database.save_as", path is null ? null : new() { ["output_path"] = path.Replace("{root}", box.Root) });
        Assert.Equal("blocked", (string)answer["status"]!);
        Assert.StartsWith(code, (string)answer["reason"]!);
    }
}
