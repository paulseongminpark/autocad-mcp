using System.Security.Cryptography;
using System.Text.Json.Nodes;
using AutocadMcp.Host;
using AutocadMcp.Ir;

namespace AutocadMcp.Tests;

public sealed class ReadingTests
{
    readonly string root = Scratch.New("reading");
    readonly List<Order> orders = [];

    static CancellationToken Stop => TestContext.Current.CancellationToken;
    string Dwg => Path.Combine(root, "평면도.dwg");
    string Out => Path.Combine(root, "out");
    string At(string name) => Path.Combine(Out, name);
    static string Sha(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));

    public ReadingTests() => File.WriteAllText(Dwg, "drawing");

    sealed class Scripted(List<Order> orders, Func<Order, Answer> play) : IEngine
    {
        public Task<Answer> Run(Order order, CancellationToken stop)
        {
            orders.Add(order);
            return Task.FromResult(play(order));
        }

        public Task<Played> Play(Script script, CancellationToken stop) => throw new InvalidOperationException("reading plays no script");
    }

    static Func<Order, Answer> Gives(string name) => order =>
    {
        var answer = Drawn.Engine(name);
        File.WriteAllText(order.Steps[0].Answer!, answer.ToJsonString(Json.Tight));
        var step = new JsonObject { ["operation"] = order.Steps[0].Operation, ["answer"] = order.Steps[0].Answer, ["status"] = answer["status"]!.DeepClone() };
        foreach (var key in (string[])["error_code", "error"])
            if (answer[key] is { } value) step[key] = value.DeepClone();
        return new(new JsonObject { ["steps"] = new JsonArray(step), ["status"] = answer["status"]!.DeepClone() }, "", 1);
    };

    async Task<JsonObject> Read(Func<Order, Answer> play, JsonObject? args = null)
    {
        var services = new Services(new Home(root), new Scripted(orders, play));
        return await Server.Envelope("cad.inspect_drawing", args ?? new JsonObject { ["dwg"] = Dwg, ["out"] = Out }, services, Stop);
    }

    async Task<JsonObject> Result(Func<Order, Answer> play, JsonObject? args = null)
    {
        var answer = await Read(play, args);
        Assert.True((bool)answer["ok"]!, answer.ToJsonString());
        return answer["result"]!.AsObject();
    }

    [Fact]
    public async Task A_read_that_was_done_again_says_so()
    {
        var told = await Result(order => Gives("kinds")(order).Warn(Answer.Restarted));
        Assert.Equal(("ok", $"[\"{Answer.Restarted}\"]"), ((string?)told["status"], told["warnings"]?.ToJsonString()));
        Assert.Equal(told["warnings"]!.ToJsonString(), Json.ReadObject(At("cad_result.json"))["warnings"]?.ToJsonString());
    }

    [Fact]
    public async Task A_read_that_failed_says_that_it_was_done_again()
    {
        var told = await Read(_ => new Answer(new JsonObject { ["status"] = "error", ["error_code"] = "eBadDwgHeader", ["error"] = "not a drawing" }, "", 1).Warn(Answer.Restarted));
        Assert.Equal(("error", $"[\"{Answer.Restarted}\"]"), ((string?)told["result"]!["status"], told["result"]!["warnings"]?.ToJsonString()));
    }

    [Fact]
    public async Task A_read_drawing_is_ok_and_names_its_files()
    {
        var before = Sha(Dwg);
        var told = await Result(Gives("kinds"));
        Assert.Equal("ok", (string?)told["status"]);
        Assert.Equal("ok", (string?)told["result_status"]);
        Assert.Equal(68, (int)told["entity_count"]!);
        Assert.True((bool)told["original_unchanged"]!);
        Assert.Equal(At("dwg_graph_ir.json"), (string?)told["dwg_graph_ir"]);
        Assert.Equal(At("cad_job.json"), (string?)told["cad_job"]);
        Assert.Equal(At("cad_result.json"), (string?)told["cad_result"]);
        Assert.Equal(At("stdout.txt"), (string?)told["stdout"]);
        Assert.Null(told["reason"]);
        Assert.Equal(before, Sha(Dwg));

        var ir = Json.ReadObject(At("dwg_graph_ir.json"));
        Assert.Equal(before, (string?)ir["source"]!["sha256"]);
        Assert.Equal(Dwg, (string?)ir["source"]!["original_path"]);
        Assert.Equal(7, (int)ir["source"]!["byte_size"]!);
        Assert.Equal("native_objectarx", (string?)ir["source"]!["extractor"]);
        Assert.Equal("inspect.database.graph", (string?)ir["source"]!["producer"]!["operation"]);
    }

    [Fact]
    public async Task The_engine_opens_the_original_and_is_never_asked_to_save()
    {
        await Result(Gives("kinds"));
        var order = Assert.Single(orders);
        Assert.Equal(Dwg, order.Drawing);
        Assert.Null(order.SaveAs);
        Assert.Equal("inspect.database.graph", Assert.Single(order.Steps).Operation);
    }

    [Fact]
    public async Task The_side_files_hold_what_outside_readers_look_for()
    {
        await Result(Gives("kinds"));
        var job = Json.ReadObject(At("cad_job.json"));
        Assert.Equal(Dwg, (string?)job["input"]!["original_path"]);
        Assert.Equal(Sha(Dwg), (string?)job["input"]!["sha256"]);

        var result = Json.ReadObject(At("cad_result.json"));
        Assert.Equal("ok", (string?)result["status"]);
        Assert.Equal(At("dwg_graph_ir.json"), (string?)result["ir_ref"]);
        Assert.Equal(Sha(Dwg), (string?)result["original"]!["sha256_before"]);
        Assert.Equal(Sha(Dwg), (string?)result["original"]!["sha256_after"]);
        Assert.True((bool)result["original"]!["unchanged"]!);

        var output = Json.ReadObject(At("stdout.txt"));
        var engine = output["execution"]!["engine_output"]!;
        Assert.Equal("PASS", (string?)output["status"]);
        Assert.Equal(0, (int)engine["engine_exit_code"]!);
        Assert.False((bool)engine["save_command_issued"]!);
        Assert.Equal((string?)engine["working_sha256_before"], (string?)engine["working_sha256_after"]);
        Assert.Equal("native_cad_job_result.json", Path.GetFileName((string?)engine["result_json"]));

        var native = File.ReadAllText((string)engine["result_json"]!);
        Assert.EndsWith("\"status\":\"ok\"}", native);
        var graph = Json.ParseObject(native);
        Assert.Equal(Names.Of("autocad_native_job_result.v1"), (string?)graph["schema"]);
        Assert.Equal("native_objectarx", (string?)graph["engine"]);
        Assert.True(JsonNode.DeepEquals(Drawn.Engine("kinds")["result"], graph["result"]));
    }

    [Theory]
    [InlineData("""{"mode":"graph"}""")]
    [InlineData("""{"mode":"extract"}""")]
    [InlineData("""{"mode":"rich"}""")]
    [InlineData("""{"include_rich":true}""")]
    public async Task Every_mode_reads_the_whole_drawing_and_only_rich_names_the_engines_answer(string extra)
    {
        var args = Json.ParseObject(extra);
        args["dwg"] = Dwg;
        args["out"] = Out;
        await Result(Gives("kinds"), args);
        var ir = Json.ReadObject(At("dwg_graph_ir.json"));
        Assert.Equal("native_full", (string?)ir["coverage_level"]);
        Assert.NotEmpty(ir["symbol_tables"]!["linetypes"]!.AsArray());

        var named = (string)Json.ReadObject(At("cad_result.json"))["result_ref"]!;
        var engine = Json.ReadObject(At("stdout.txt"))["execution"]!["engine_output"]!;
        if (extra.Contains("rich"))
        {
            Assert.Equal((At("native_cad_job_result.json"), false), (named, File.Exists(At("extract.json"))));
            Assert.Null(engine["extract_json"]);
            return;
        }
        Assert.Equal((At("extract.json"), named), (named, (string?)engine["extract_json"]));
        var listed = Json.ReadObject(named);
        Assert.Equal(63, listed["entities"]!.AsArray().Count);
        Assert.True(JsonNode.DeepEquals(listed["summary"], engine["extract_summary"]));
    }

    [Fact]
    public async Task The_older_argument_names_work()
    {
        var told = await Result(Gives("blank"), new JsonObject { ["dwg_path"] = Dwg, ["out_dir"] = Out });
        Assert.Equal("ok", (string?)told["status"]);
        Assert.Equal(0, (int)told["entity_count"]!);
    }

    [Fact]
    public async Task A_missing_drawing_is_blocked_before_the_engine_starts()
    {
        var absent = Path.Combine(root, "없음.dwg");
        var told = await Result(Gives("kinds"), new JsonObject { ["dwg"] = absent, ["out"] = Out });
        Assert.Equal("blocked", (string?)told["status"]);
        Assert.Equal("input DWG not found", (string?)told["reason"]);
        Assert.Null(told["stdout"]);
        Assert.Empty(orders);
        var result = Json.ReadObject(At("cad_result.json"));
        Assert.Equal("blocked", (string?)result["status"]);
        Assert.Equal("PRECONDITION_FAILED", (string?)result["error"]!["code"]);
        Assert.Equal(absent, (string?)Json.ReadObject(At("cad_job.json"))["input"]!["original_path"]);
        Assert.False(File.Exists(At("dwg_graph_ir.json")));
    }

    [Fact]
    public async Task A_drawing_another_program_locks_is_blocked()
    {
        using var held = new FileStream(Dwg, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var told = await Result(Gives("kinds"));
        Assert.Equal("blocked", (string?)told["status"]);
        Assert.StartsWith("input DWG cannot be read", (string?)told["reason"]);
        Assert.Empty(orders);
    }

    [Fact]
    public async Task Broken_entities_make_the_read_partial()
    {
        var told = await Result(Gives("broken"));
        Assert.Equal("partial", (string?)told["status"]);
        Assert.Equal("AutoCAD could not read every entity completely; incomplete handles: 85, 82, 7F", (string?)told["reason"]);
        Assert.Equal(6, (int)told["entity_count"]!);
        Assert.Equal(6, Json.ReadObject(At("dwg_graph_ir.json"))["entities"]!.AsArray().Count);
        var result = Json.ReadObject(At("cad_result.json"));
        Assert.Equal("partial", (string?)result["status"]);
        Assert.Equal("POPULATION_INCOMPLETE", (string?)result["error"]!["code"]);
        Assert.Equal("ROUTE_NONZERO", (string?)Json.ReadObject(At("stdout.txt"))["status"]);
        var native = Json.ReadObject(At("native_cad_job_result.json"));
        Assert.Equal("error", (string?)native["status"]);
        Assert.Equal("POPULATION_INCOMPLETE", (string?)native["error_code"]);
    }

    [Fact]
    public async Task A_failed_read_is_an_error_and_leaves_no_earlier_record()
    {
        await Result(Gives("kinds"));
        var told = await Result(_ => throw new EngineFailure("HOST_UNAVAILABLE", "no console", "last words"));
        Assert.Equal("error", (string?)told["status"]);
        Assert.Equal("no console", (string?)told["reason"]);
        Assert.Null(told["dwg_graph_ir"]);
        Assert.False(File.Exists(At("dwg_graph_ir.json")));
        Assert.False(File.Exists(At("native_cad_job_result.json")));
        Assert.False(File.Exists(At("extract.json")));
        Assert.Equal("HOST_UNAVAILABLE", (string?)Json.ReadObject(At("cad_result.json"))["error"]!["code"]);
        var output = Json.ReadObject(At("stdout.txt"));
        Assert.Equal("ROUTE_NONZERO", (string?)output["status"]);
        Assert.Equal("last words", (string?)output["execution"]!["engine_output"]!["stdout_tail"]);
        Assert.Null(output["execution"]!["engine_output"]!["result_json"]);
    }

    [Fact]
    public async Task A_file_the_engine_cannot_open_is_an_error()
    {
        var told = await Result(_ => new(new JsonObject { ["status"] = "error", ["error_code"] = "DRAWING_UNREADABLE", ["error"] = "eInvalidInput" }, "", 1));
        Assert.Equal("error", (string?)told["status"]);
        Assert.Equal("eInvalidInput", (string?)told["reason"]);
        Assert.Equal("DRAWING_UNREADABLE", (string?)Json.ReadObject(At("cad_result.json"))["error"]!["code"]);
    }

    [Fact]
    public async Task A_drawing_that_changes_while_it_is_read_is_partial()
    {
        var told = await Result(order =>
        {
            File.AppendAllText(Dwg, "!");
            return Gives("kinds")(order);
        });
        Assert.Equal("partial", (string?)told["status"]);
        Assert.Equal("the drawing changed while it was being read", (string?)told["reason"]);
        Assert.False((bool)told["original_unchanged"]!);
    }

    [Theory]
    [InlineData("""{"out":"x"}""", "missing required args: dwg")]
    [InlineData("""{"dwg":"x"}""", "missing required args: out")]
    [InlineData("""{"dwg":5,"out":"x"}""", "dwg must be a string, got Number")]
    public async Task Wrong_arguments_are_refused(string args, string error)
    {
        var answer = await Read(Gives("kinds"), Json.ParseObject(args));
        Assert.False((bool)answer["ok"]!);
        Assert.Contains(error, (string?)answer["error"]);
        Assert.Empty(orders);
    }

    [Fact]
    public async Task The_command_line_prints_the_same_answer()
    {
        using var output = new StringWriter();
        using var errors = new StringWriter();
        var services = new Services(new Home(root), new Scripted(orders, Gives("kinds")));
        Assert.Equal(0, await CommandLine.Run(["inspect", "--dwg", Dwg, "--out", Out, "--mode", "rich"], services, output, errors, Stop));
        Assert.Equal("ok", (string?)Json.ParseObject(output.ToString())["status"]);
    }
}
