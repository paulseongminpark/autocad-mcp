using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using AutocadMcp.Host;
using AutocadMcp.Ir;

namespace AutocadMcp.Tests;

public sealed class MembershipTests : IDisposable
{
    const string W1 = "X-평면도(기본형)$0$W1", W2 = "X-평면도(기본형)$0$W2";
    static readonly Maker By = new(@"C:\acad\accoreconsole.exe", "26.0.60.0", "AutocadMcp.Engine.dll", new('a', 64));
    static CancellationToken Stop => TestContext.Current.CancellationToken;

    readonly string root = Directory.CreateTempSubdirectory("membership").FullName;
    readonly List<Order> orders = [];

    public MembershipTests() => File.WriteAllText(Dwg, "drawing");

    public void Dispose() => Directory.Delete(root, true);

    string Dwg => Path.Combine(root, "평면도.dwg");
    string Out => Path.Combine(root, "out");
    string At(string name) => Path.Combine(Out, name);
    JsonObject Receipt => Json.ReadObject(At("display_membership_receipt.json"));
    static string Data(string name, [CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "data", "membership", name);

    sealed class Scripted(List<Order> orders, Func<Order, Answer> play) : IEngine
    {
        public Task<Answer> Run(Order order, CancellationToken stop)
        {
            orders.Add(order);
            return Task.FromResult(play(order));
        }

        public Task<Played> Play(Script script, CancellationToken stop) => throw new InvalidOperationException("membership plays no script");
    }

    static Answer Said(Order order, string file)
    {
        File.Copy(file, order.Steps[0].Answer!);
        return new(new JsonObject { ["steps"] = new JsonArray(new JsonObject { ["answer"] = order.Steps[0].Answer, ["status"] = "ok" }), ["status"] = "ok" }, "", 12) { By = By, Process = 7 };
    }

    static Answer Finds(Order order) => Said(order, Data("answer.json"));

    static Func<Order, Answer> Fails(string code, string error) => _ =>
        new(new JsonObject { ["steps"] = new JsonArray(new JsonObject { ["status"] = "error", ["error_code"] = code, ["error"] = error }), ["status"] = "error" }, "", 12) { By = By };

    JsonObject Args(params (string Name, JsonNode? Value)[] changed)
    {
        var args = new JsonObject { ["dwg"] = Dwg, ["target_layers"] = new JsonArray(W1, W2), ["geometry_scope"] = "linear_segments_v1", ["out"] = Out };
        foreach (var (name, value) in changed) args[name] = value;
        return args;
    }

    Task<JsonObject> Ask(JsonObject args, Func<Order, Answer>? play = null) =>
        Server.Envelope("cad.inspect_display_membership", args, new Services(new Home(root), new Scripted(orders, play ?? Finds)), Stop);

    async Task<JsonObject> Told(JsonObject args, Func<Order, Answer>? play = null)
    {
        var answer = await Ask(args, play);
        Assert.True((bool)answer["ok"]!, answer.ToJsonString());
        return answer["result"]!.AsObject();
    }

    async Task Refuses(string reason, params (string Name, JsonNode? Value)[] changed)
    {
        var told = await Told(Args(changed));
        Assert.Equal("BLOCKED", (string?)told["status"]);
        Assert.Equal(reason, (string?)told["reason"]);
        Assert.False((bool)told["executed"]!);
        Assert.Empty(orders);
        Assert.Equal(At("display_membership_receipt.json"), (string?)told["receipt"]);
        told.Remove("receipt");
        Assert.True(JsonNode.DeepEquals(told, Receipt));
    }

    [Fact]
    public async Task Shown_segments_get_the_ids_the_old_tool_published()
    {
        await Told(Args());
        var targets = Json.ReadObject(At("target_population_oracle.json"))["targets"]!.AsArray();
        var ids = new JsonObject(targets.Select(t => KeyValuePair.Create((string)t!["layer"]!, (JsonNode?)t["native_visible_segment_ids"]!.DeepClone())));
        Assert.True(JsonNode.DeepEquals(Json.ReadObject(Data("ids.json")), ids), ids.ToJsonString());
        Assert.Equal(["target-001", "target-002"], targets.Select(t => (string?)t!["target_id"]));
        Assert.Equal([6094, 3742], targets.Select(t => (int)t!["expected_source_segments"]!));
        Assert.Equal([1618, 1000], targets.Select(t => (int)t!["native_source_entity_templates"]!));
    }

    [Fact]
    public async Task A_pass_binds_every_file_by_its_hash()
    {
        var told = await Told(Args());
        Assert.Equal("PASS", (string?)told["status"]);
        Assert.True((bool)told["executed"]!);
        Assert.True((bool)told["original_unchanged"]!);
        Assert.Equal(6, (int)told["native_visible_source_segments"]!);
        Assert.Equal(By.EngineSha256, (string?)told["engine"]!["engine_sha256"]);
        told.Remove("receipt");
        Assert.True(JsonNode.DeepEquals(told, Receipt));

        var binding = Json.ReadObject(At("display_membership_binding.json"));
        var hashes = told["final_evidence_sha256"]!;
        foreach (var (key, path) in new (string, string)[]
        {
            ("source", Dwg), ("staged_dwg", (string)binding["staged_path"]!), ("native_job_out", (string)binding["native_job_out_path"]!),
            ("attended_final_receipt", (string)binding["attended_final_receipt"]!["path"]!), ("native_build_manifest", (string)binding["native_build_manifest"]!["path"]!),
            ("binding", At("display_membership_binding.json")), ("observation_oracle", At("target_population_oracle.json"))
        }) Assert.Equal(PatchFolder.Hash(path), (string?)hashes[key]);
        foreach (var evidence in Json.ReadObject(At("target_population_oracle.json"))["evidence"]!.AsArray())
            Assert.Equal(PatchFolder.Hash((string)evidence!["path"]!), (string?)evidence["sha256"]);
    }

    [Fact]
    public async Task The_engine_gets_the_drawing_the_layers_the_scope_and_the_limit()
    {
        await Told(Args(("timeout", 5)));
        var order = Assert.Single(orders);
        Assert.Equal(Dwg, order.Drawing);
        Assert.Null(order.SaveAs);
        Assert.Equal(TimeSpan.FromSeconds(5), order.Limit);
        Assert.True(JsonNode.DeepEquals(new JsonObject { ["target_layers"] = new JsonArray(W1, W2), ["geometry_scope"] = "linear_segments_v1" }, order.Steps[0].Args));
    }

    [Fact]
    public async Task Only_the_drawing_and_the_layers_are_needed()
    {
        var told = await Told(new JsonObject { ["dwg_path"] = Dwg, ["target_layers"] = new JsonArray(W1, W2) });
        Assert.Equal("PASS", (string?)told["status"]);
        Assert.StartsWith(Path.Combine(root, "runs", "display_membership_"), (string?)told["out_dir"]);
        Assert.Equal("strict_layer_entities_v1", (string?)orders[0].Steps[0].Args!["geometry_scope"]);
        Assert.Equal(TimeSpan.FromSeconds(240), orders[0].Limit);
    }

    [Fact]
    public Task An_unknown_scope_is_refused() => Refuses("geometry_scope must be strict_layer_entities_v1 or linear_segments_v1", ("geometry_scope", "x"));

    [Fact]
    public Task No_layers_are_refused() => Refuses("target_layers must be non-empty and unique", ("target_layers", new JsonArray()));

    [Fact]
    public Task A_layer_twice_is_refused() => Refuses("target_layers must be non-empty and unique", ("target_layers", new JsonArray(W1, W1)));

    [Fact]
    public Task A_blank_layer_is_refused() => Refuses("every target layer must be a non-empty string", ("target_layers", new JsonArray(" ")));

    [Fact]
    public Task A_missing_drawing_is_refused() => Refuses($"input DWG not found or not a .dwg file: {root}/none.dwg", ("dwg", $"{root}/none.dwg"));

    [Fact]
    public Task Another_kind_of_file_is_refused()
    {
        var file = Path.Combine(root, "plan.txt");
        File.WriteAllText(file, "");
        return Refuses($"input DWG not found or not a .dwg file: {file}", ("dwg", file));
    }

    [Theory]
    [InlineData(@"C:\membership-outside\o")]
    [InlineData(@"D:\20_runs")]
    [InlineData(@"D:\20_runs_other\o")]
    public async Task A_folder_outside_the_permitted_ones_is_not_touched(string folder)
    {
        var existed = Directory.Exists(folder);
        var told = await Told(Args(("out", folder)));
        Assert.Equal("BLOCKED", (string?)told["status"]);
        Assert.StartsWith("unsafe display-membership output directory: ", (string?)told["reason"]);
        Assert.False((bool)told["output_validation"]!["valid"]!);
        Assert.Null(told["receipt"]);
        Assert.Equal(existed, Directory.Exists(folder));
        Assert.Empty(orders);
    }

    [Fact]
    public async Task Earlier_results_are_never_replaced()
    {
        await Told(Args());
        var before = File.ReadAllText(At("display_membership_receipt.json"));
        var told = await Told(Args());
        Assert.Equal("BLOCKED", (string?)told["status"]);
        Assert.Contains("is not fresh", (string?)told["reason"]);
        Assert.True((bool)told["evidence_preserved"]!);
        Assert.Equal(before, File.ReadAllText(At("display_membership_receipt.json")));
        Assert.Single(orders);
    }

    [Fact]
    public async Task A_file_in_place_of_the_folder_is_refused()
    {
        File.WriteAllText(Out, "");
        var told = await Told(Args());
        Assert.Equal("BLOCKED", (string?)told["status"]);
        Assert.StartsWith("cannot create display-membership output directory", (string?)told["reason"]);
    }

    [Theory]
    [InlineData("TARGET_ENTITY_TYPE_UNSUPPORTED", "BLOCKED")]
    [InlineData("OPERATION_NOT_IMPLEMENTED", "NEEDS_BUILD")]
    public async Task An_engine_refusal_keeps_its_code_and_words(string code, string status)
    {
        var told = await Told(Args(), Fails(code, "A1 is ARC"));
        Assert.Equal((status, code, "A1 is ARC", true), ((string?)told["status"], (string?)told["error_code"], (string?)told["reason"], (bool)told["executed"]!));
        Assert.False(File.Exists(At("target_population_oracle.json")));
        Assert.Equal(status, (string?)Receipt["status"]);
    }

    [Fact]
    public async Task An_engine_that_does_not_answer_is_blocked_with_its_log()
    {
        var told = await Told(Args(), _ => throw new EngineFailure("TIMEOUT", "no answer within 5 s", "last words"));
        Assert.Equal(("BLOCKED", "TIMEOUT", "no answer within 5 s", "last words"), ((string?)told["status"], (string?)told["error_code"], (string?)told["reason"], (string?)told["log"]));
        Assert.True((bool)told["original_unchanged"]!);
    }

    [Fact]
    public async Task A_drawing_that_changes_meanwhile_is_no_pass()
    {
        var told = await Told(Args(), order =>
        {
            File.WriteAllText(Dwg, "another drawing");
            return Finds(order);
        });
        Assert.Equal("BLOCKED", (string?)told["status"]);
        Assert.False((bool)told["original_unchanged"]!);
        Assert.Equal("BLOCKED", (string?)Receipt["status"]);
    }

    [Fact]
    public async Task Wrong_kinds_of_arguments_are_errors()
    {
        foreach (var (name, value) in new (string, JsonNode?)[] { ("target_layers", W1), ("target_layers", new JsonArray(3)), ("target_layers", null), ("dwg", 3), ("timeout", 0), ("timeout", "5") })
            Assert.False((bool)(await Ask(Args((name, value))))["ok"]!, $"{name} = {value}");
        Assert.Empty(orders);
    }

    [Fact]
    [Trait("needs", "autocad")]
    public async Task A_real_console_finds_a_real_line()
    {
        var home = Home.Find();
        try { _ = home.Autocad.Version; }
        catch (EngineFailure e) { Assert.Skip(e.Message); }
        var here = new Home(home.Root, Directory.CreateTempSubdirectory("autocad-mcp-").FullName);
        var engine = new Consoles(here);
        var drawn = Path.Combine(root, "선.dwg");
        var line = new JsonObject { ["start"] = new JsonArray(0, 0), ["end"] = new JsonArray(5, 5), ["layer"] = "벽" };
        Assert.True((await engine.Run(new Order(Path.Combine(AppContext.BaseDirectory, "data", "blank.dwg"), [new Step("write.entity.line", line)], drawn), Stop)).Ok);
        var answer = await Server.Envelope("cad.inspect_display_membership", new JsonObject { ["dwg"] = drawn, ["target_layers"] = new JsonArray("벽"), ["out"] = Out }, new Services(here, engine), Stop);
        Assert.Equal("PASS", (string?)answer["result"]!["status"]);
        Assert.Equal(1, (int)answer["result"]!["native_visible_source_segments"]!);
        var shown = Json.ReadObject(At("native_cad_job_result.json"))["result"]!["records"]![0]!;
        Assert.True(JsonNode.DeepEquals(new JsonArray(5, 5), shown["p1_world"]), shown.ToJsonString());
    }
}
