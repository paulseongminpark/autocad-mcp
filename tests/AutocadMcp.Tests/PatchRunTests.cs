using System.Text.Json.Nodes;
using AutocadMcp.Host;
using AutocadMcp.Ir;
using static AutocadMcp.Tests.PatchTexts;

namespace AutocadMcp.Tests;

public class PatchRunTests
{
    const string BadHandle = """{"operation":"set_layer","args":{"handle":"FFFF","layer":"0"}}""", Quick = """{"enabled":true}""", Full = """{"enabled":true,"pre_inspect":"full","post_inspect":"full"}""";

    static string Status(JsonObject result) => (string)result["status"]!;

    [Theory]
    [InlineData(null)]
    [InlineData(Quick)]
    [InlineData(Full)]
    public async Task Every_operation_applied_is_ok(string? batch)
    {
        var bench = new PatchBench("7F");
        var result = await bench.Apply(Make(Line + "," + Line.Replace("\"line\"", "\"two\"")), batch);
        Assert.Equal("ok", Status(result));
        Assert.Equal((2, 2, 2), ((int)result["op_count_applied"]!, (int)result["batch"]!["ops_total"]!, (int)result["batch"]!["ops_ok"]!));
        Assert.Equal(bench.Output, (string?)result["staged_output"]);
        Assert.Equal(3, bench.Entities().Count);
        Assert.Single(bench.Entities(bench.Drawing));
        Assert.True((bool)result["original_unchanged"]!["unchanged"]!);
    }

    [Theory]
    [InlineData("patch_per_op", null, "artifacts batch")]
    [InlineData("patch_small_batches", Full, "artifacts batch staged_pre")]
    public async Task An_answer_keeps_the_recorded_fields(string name, string? batch, string changed)
    {
        var (bench, recorded) = (new PatchBench(), Recorded(name));
        var (old, result) = ((JsonObject)recorded["answer"]!, await bench.Apply(recorded["patch"]!, batch));
        Assert.Empty(old.Select(p => p.Key).Except(result.Select(p => p.Key)).Except(changed.Split(' ')));
        foreach (var field in (string[])["schema", "status", "patch_id", "op_count_applied", "validation_status"])
            Assert.True(JsonNode.DeepEquals(old[field], result[field]), $"{field}: {result[field]}");
    }

    [Fact]
    public async Task The_drawing_is_read_before_and_after_by_orders_that_only_read()
    {
        var bench = new PatchBench();
        await bench.Apply(Make(Line));
        Assert.Equal([(bench.Drawing, "inspect.database.graph", false), (bench.Drawing, "write.entity.line", true), (bench.Output, "inspect.database.graph", false)],
            bench.Engine.Orders.Select(o => (o.Drawing!, Assert.Single(o.Steps).Operation, o.SaveAs is not null)));
    }

    [Fact]
    public async Task Reading_can_be_skipped_and_then_conditions_are_not_evaluated()
    {
        var bench = new PatchBench();
        var result = await bench.Apply(Make(Line, """[{"subject":"entity_count","op":"delta_eq","value":1}]"""), """{"enabled":true,"pre_inspect":"skip","post_inspect":"skip","resume":false}""");
        Assert.Equal("ok", Status(result));
        Assert.Equal("not_evaluated", (string?)result["conditions"]!["postconditions"]![0]!["status"]);
        Assert.Equal(["write.entity.line"], bench.Engine.Operations);
        Assert.Null(result["entity_count_before"]);
    }

    [Fact]
    public async Task Preconditions_are_checked_even_when_reading_is_skipped()
    {
        var bench = new PatchBench();
        var result = await bench.Apply(Make(Line, before: """[{"subject":"entity_count","op":"eq","value":5}]"""), Quick);
        Assert.Equal("blocked", Status(result));
        Assert.Equal(["inspect.database.graph"], bench.Engine.Operations);
        Assert.False(File.Exists(bench.Output));
    }

    [Fact]
    public async Task The_time_limit_reaches_the_engine()
    {
        var bench = new PatchBench();
        await bench.Apply(Make(Line), """{"enabled":true,"pre_inspect":"full","post_inspect":"full","batch_timeout_ms":1500.0}""");
        Assert.Equal(3, bench.Engine.Orders.Count);
        Assert.All(bench.Engine.Orders, order => Assert.Equal(TimeSpan.FromMilliseconds(1500), order.Limit));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(Quick)]
    public async Task A_failed_operation_saves_nothing_and_is_named(string? batch)
    {
        var bench = new PatchBench("7F");
        var result = await bench.Apply(Make(Line + "," + BadHandle + "," + Line), batch);
        Assert.Equal("partial", Status(result));
        Assert.Equal((1, "set_layer", "modify.entity.common", "ENTITY_NOT_FOUND"),
            ((int)result["failed_op"]!["index"]!, (string?)result["failed_op"]!["operation"], (string?)result["failed_op"]!["native_op"], (string?)result["failed_op"]!["error_code"]));
        Assert.Contains("FFFF", (string?)result["reason"]);
        Assert.Equal((3, 1, 0), ((int)result["batch"]!["ops_total"]!, (int)result["batch"]!["ops_ok"]!, (int)result["op_count_applied"]!));
        Assert.Null(result["staged_output"]);
        Assert.Empty(Directory.GetFiles(bench.Out, "*.dwg"));
        Assert.True((bool)result["original_unchanged"]!["unchanged"]!);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(Quick)]
    public async Task A_patch_that_carries_on_saves_what_worked_and_names_what_did_not(string? batch)
    {
        var bench = new PatchBench("7F");
        var patch = Make(Line + "," + BadHandle + "," + Line.Replace("\"line\"", "\"two\""), policy: """{"staged_copy":true,"stop_on_error":false}""");
        foreach (var turn in (string[])["first", "again"])
        {
            var result = await bench.Apply(patch, batch);
            Assert.Equal(("partial", turn == "again"), (Status(result), result["already_applied"] is not null));
            Assert.Contains("1 operation(s) failed and were left out: [1] set_layer: ENTITY_NOT_FOUND", (string?)result["reason"]);
            Assert.Equal((3, 2, 2), ((int)result["batch"]!["ops_total"]!, (int)result["batch"]!["ops_ok"]!, (int)result["op_count_applied"]!));
            Assert.Equal(1, (int)Assert.Single((JsonArray)result["failed_ops"]!)!["index"]!);
        }
        Assert.Equal(3, bench.Entities().Count);
    }

    [Theory]
    [InlineData("""{"staged_copy":true,"stop_on_error":false}""", BadHandle)]
    [InlineData("""{"staged_copy":true,"stop_on_error":false,"atomic":true}""", Line + "," + BadHandle)]
    public async Task Nothing_is_saved_when_nothing_worked_or_the_patch_is_atomic(string policy, string operations)
    {
        var bench = new PatchBench("7F");
        var result = await bench.Apply(Make(operations, policy: policy));
        Assert.Equal(("partial", 0), (Status(result), (int)result["op_count_applied"]!));
        Assert.Contains("nothing was saved", (string?)result["reason"]);
        Assert.Empty(Directory.GetFiles(bench.Out, "*.dwg"));
    }

    [Fact]
    public async Task A_dry_run_policy_plans_and_applies_nothing()
    {
        var bench = new PatchBench();
        var planned = await bench.Apply(Make(Line, policy: """{"staged_copy":true,"dry_run":true}"""));
        Assert.Equal("planned", Status(planned));
        Assert.Contains("policy.dry_run is true", planned["notes"]!.ToJsonString());
        Assert.Empty(bench.Engine.Orders);
        Assert.False(File.Exists(bench.Output));
        Assert.Equal("ok", Status(await bench.Apply(Make(Line))));
    }

    [Fact]
    public async Task A_warning_of_the_engine_reaches_the_answer()
    {
        var bench = new PatchBench();
        bench.Engine.Warning = "eDegenerateGeometry";
        var result = await bench.Apply(Make(Line));
        Assert.Equal("eDegenerateGeometry", (string?)result["applied_ops"]![0]!["warnings"]![0]);
        Assert.Equal("[\"eDegenerateGeometry\"]", result["warnings"]!.ToJsonString());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task A_patch_that_was_done_again_says_so(int which)
    {
        var bench = new PatchBench();
        var asked = 0;
        bench.Engine.Answers = answer => asked++ == which ? answer.Warn(Answer.Restarted) : answer;
        var result = await bench.Apply(Make(Line));
        Assert.Equal((3, $"[\"{Answer.Restarted}\"]", null), (asked, result["warnings"]!.ToJsonString(), result["applied_ops"]![0]!["warnings"]));
        Assert.Equal(result.ToJsonString(), Json.ReadObject((string)result["out_dir"]! + "/result.json").ToJsonString());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task A_patch_that_failed_says_that_it_was_done_again(int which)
    {
        var bench = new PatchBench();
        var asked = 0;
        bench.Engine.Answers = answer => asked++ == which ? answer.Warn(Answer.Restarted) : answer;
        var result = await bench.Apply(Make(BadHandle));
        Assert.Equal(("partial", 2, $"[\"{Answer.Restarted}\"]"), (Status(result), asked, result["warnings"]?.ToJsonString()));
    }

    [Theory]
    [InlineData(null, "partial")]
    [InlineData(Quick, "blocked")]
    public async Task A_patch_whose_first_operation_fails_has_done_nothing(string? batch, string status) =>
        Assert.Equal(status, Status(await new PatchBench().Apply(Make(BadHandle), batch)));

    [Theory]
    [InlineData(null)]
    [InlineData(Quick)]
    public async Task Leaving_out_an_unknown_operation_is_partial(string? batch)
    {
        var bench = new PatchBench();
        var result = await bench.Apply(Make("""{"operation":"create_hatch"},""" + Line), batch);
        Assert.Equal("partial", Status(result));
        Assert.Equal("1 operation(s) are unknown and were not applied: [0] create_hatch", (string?)result["reason"]);
        Assert.Equal((0, "create_hatch", "deferred"), ((int)result["deferred_ops"]![0]!["index"]!, (string?)result["deferred_ops"]![0]!["operation"], (string?)result["deferred_ops"]![0]!["status"]));
        Assert.Single(bench.Entities());
    }

    [Theory]
    [InlineData("""{"operation":"create_hatch"}""", """{"staged_copy":true}""")]
    [InlineData("""{"operation":"create_hatch"},""" + Line, """{"staged_copy":true,"atomic":true}""")]
    public async Task Nothing_runs_when_no_operation_is_known_or_the_patch_is_atomic(string operations, string policy)
    {
        var bench = new PatchBench();
        var result = await bench.Apply(Make(operations, policy: policy));
        Assert.Equal("not_implemented", Status(result));
        Assert.StartsWith("unknown patch operation 'create_hatch', nothing was applied (known: append_block_entity, ", (string?)result["reason"]);
        Assert.Empty(bench.Engine.Orders);
    }

    [Theory]
    [InlineData(Line, "[]", """{"staged_copy":true}""", "guards failed: require_validation")]
    [InlineData(Line, Grows, """{"staged_copy":true,"write_mode":"write_original"}""", "risk classified blocked: policy.write_mode=write_original targets the original/active doc")]
    [InlineData(Line, Grows, "{}", "schema validation failed: policy.staged_copy must be true (original-DWG safety)")]
    public async Task A_patch_that_may_not_run_is_blocked(string operations, string after, string policy, string reason)
    {
        var bench = new PatchBench();
        var result = await bench.Apply(Make(operations, after, policy: policy));
        Assert.Equal(("blocked", reason), (Status(result), (string?)result["reason"]));
        Assert.Null(result["original_unchanged"]);
        Assert.Empty(bench.Engine.Orders);
    }

    [Fact]
    public async Task A_missing_drawing_is_blocked()
    {
        var bench = new PatchBench();
        var missing = Path.Combine(bench.Root, "nope.dwg");
        var result = await bench.Call("cad.patch_apply_staged", ("patch", Make(Line)), ("dwg", missing), ("out", bench.Out));
        Assert.Equal(("blocked", $"input DWG not found: {missing}"), (Status(result), (string?)result["reason"]));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(Quick)]
    public async Task A_drawing_the_engine_cannot_open_is_an_error(string? batch)
    {
        var bench = new PatchBench();
        File.WriteAllText(bench.Drawing, "not a drawing");
        var result = await bench.Apply(Make(Line), batch);
        Assert.Equal(("error", "eBadDwgHeader"), (Status(result), (string?)result["error_code"]));
        Assert.Contains("not a drawing", (string?)result["reason"]);
    }

    [Fact]
    public async Task An_engine_that_dies_is_an_error_and_a_later_call_starts_again()
    {
        var bench = new PatchBench();
        bench.Engine.Instead = _ => throw new EngineFailure("CONSOLE_DIED", "gone");
        var result = await bench.Apply(Make(Line));
        Assert.Equal(("error", "CONSOLE_DIED"), (Status(result), (string?)result["error_code"]));
        bench.Engine.Instead = _ => null;
        Assert.Equal("ok", Status(await bench.Apply(Make(Line))));
    }

    [Fact]
    public async Task An_engine_that_saves_nothing_is_an_error()
    {
        var bench = new PatchBench();
        bench.Engine.Instead = _ => new(Json.ParseObject("""{"status":"ok","steps":[{"operation":"write.entity.line","result":{},"status":"ok"}]}"""), "", 1);
        Assert.Equal("error", Status(await bench.Apply(Make(Line), Quick)));
    }

    [Theory]
    [InlineData("""[{"subject":"entity_count","op":"eq","value":9}]""", Grows, "preconditions failed, nothing was applied: entity_count eq 9 (actual 1)")]
    [InlineData("""[{"subject":"layer_exists","op":"exists","value":"A"}]""", Grows, "preconditions failed, nothing was applied: layer_exists exists A (actual false)")]
    [InlineData("[]", """[{"subject":"view_exists","op":"exists","value":"V"}]""", "conditions cannot be evaluated on this drawing, nothing was applied: view_exists exists V (the drawing IR has no views section)")]
    public async Task Conditions_that_do_not_hold_before_block_the_patch(string before, string after, string reason)
    {
        var bench = new PatchBench("7F");
        var result = await bench.Apply(Make(Line, after, before));
        Assert.Equal(("blocked", reason), (Status(result), (string?)result["reason"]));
        Assert.False(File.Exists(bench.Output));
    }

    [Fact]
    public async Task A_precondition_that_holds_lets_the_patch_run()
    {
        var bench = new PatchBench("7F");
        var result = await bench.Apply(Make(Line, before: """[{"subject":"handle_exists","op":"exists","value":"7f"}]"""));
        Assert.Equal(("ok", "pass"), (Status(result), (string?)result["conditions"]!["preconditions"]![0]!["status"]));
    }

    [Fact]
    public async Task A_postcondition_that_fails_is_partial_and_the_drawing_stays()
    {
        var bench = new PatchBench();
        var result = await bench.Apply(Make(Line, """[{"subject":"entity_count","op":"delta_eq","value":5}]"""));
        Assert.Equal(("partial", "postconditions failed: entity_count delta_eq 5 (actual 1)"), (Status(result), (string?)result["reason"]));
        Assert.Single(bench.Entities());
        Assert.Equal("fail", (string?)Json.ReadObject((string)result["journal"]!)["postconditions"]![0]!["status"]);
    }

    [Theory]
    [InlineData("diff", "compute_diff failed: broken")]
    [InlineData("check", "validate failed: broken")]
    [InlineData("post", "post-inspect failed: broken")]
    public async Task A_result_that_cannot_be_checked_is_partial(string where, string reason)
    {
        var bench = new PatchBench();
        var parts = bench.Parts;
        bench.Parts = new(
            (graph, origin, to) => { if (where == origin.Phase) throw new InvalidDataException("broken"); parts.Build(graph, origin, to); },
            (before, after, to) => where == "diff" ? throw new InvalidDataException("broken") : parts.Compare(before, after, to),
            (home, run, after, diff, patch) => where == "check" ? throw new InvalidDataException("broken") : parts.Check(home, run, after, diff, patch));
        var result = await bench.Apply(Make(Line));
        Assert.Equal(("partial", reason), (Status(result), (string?)result["reason"]));
        Assert.Single(bench.Entities());
        bench.Parts = parts;
        Assert.Equal("ok", Status(await bench.Apply(Make(Line))));
        Assert.Single(bench.Entities());
    }

    [Fact]
    public async Task The_checker_finds_the_original_hashes_in_the_journal()
    {
        var bench = new PatchBench();
        JsonNode? seen = null;
        bench.Parts = bench.Parts with { Check = (_, run, _, _, _) => { seen = Json.ReadObject(Path.Combine(run, "journal.json"))["original"]; return new() { ["status"] = "fail" }; } };
        var result = await bench.Apply(Make(Line));
        Assert.Equal(Digest.OfFile(bench.Drawing), (string?)seen!["sha256_before"]);
        Assert.Equal((string?)seen["sha256_before"], (string?)seen["sha256_after"]);
        Assert.Equal(("ok", "fail"), (Status(result), (string?)result["validation_status"]));
    }

    [Fact]
    public async Task An_original_that_changes_during_the_run_blocks_the_result()
    {
        var bench = new PatchBench();
        bench.Engine.Afterwards = order => { if (order.SaveAs is not null) File.AppendAllText(bench.Drawing, " "); };
        var result = await bench.Apply(Make(Line));
        Assert.Equal("blocked", Status(result));
        Assert.False((bool)result["original_unchanged"]!["unchanged"]!);
    }

    [Fact]
    public async Task Nothing_made_of_a_changed_original_is_kept_when_the_original_comes_back()
    {
        var bench = new PatchBench("7F");
        var original = File.ReadAllBytes(bench.Drawing);
        bench.Engine.Afterwards = order =>
        {
            if (order.SaveAs is null) File.WriteAllBytes(bench.Drawing, File.ReadAllBytes(new PatchBench("7F", "80").Drawing));
        };
        var result = await bench.Apply(Make(Line));
        Assert.Equal(("blocked", PatchSave.Changed), (Status(result), (string?)result["reason"]));
        Assert.Empty(Directory.GetFiles(bench.Out, "*.dwg"));
        bench.Engine.Afterwards = _ => { };
        File.WriteAllBytes(bench.Drawing, original);
        var again = await bench.Apply(Make(Line));
        Assert.Equal("ok", Status(again));
        Assert.Null(again["already_applied"]);
        Assert.Equal(["7F", "N1"], bench.Entities().Select(e => (string)e!["handle"]!));
    }

    [Fact]
    public async Task A_later_operation_uses_the_entity_an_earlier_one_made()
    {
        var bench = new PatchBench("7F");
        var result = await bench.Apply(Make("""{"operation":"create_hatch"},""" + Line + """,{"operation":"set_layer","args":{"handle":{"$handle":"line"},"layer":"WALL"}}"""));
        Assert.Equal("""{"handle":{"$step":0,"at":"handle"},"set_layer":"WALL"}""", bench.Engine.Writing.Steps[1].Args!.ToJsonString());
        Assert.Equal("WALL", (string?)bench.Entities()[1]!["layer"]);
        Assert.Equal((string?)bench.Entities()[1]!["handle"], (string?)result["applied_ops"]![0]!["handle"]);
    }

    [Fact]
    public async Task A_hatch_follows_the_entities_rebuilt_from_its_old_boundary()
    {
        var bench = new PatchBench();
        await bench.Apply(Make("""
            {"operation":"append_block_entity","source":{"handle":"A3"},"args":{"block_name":"DOOR","entity":{"kind":"line"}}},
            {"operation":"append_block_entity","source":{"handle":"a5"},"args":{"block_name":"DOOR","entity":{"kind":"hatch"}}},
            {"operation":"relink_hatch_assoc","args":{"block_name":"DOOR","hatch_handle":"A5","loops_source_handles":[["A3"]]}}
            """), Quick);
        Assert.Equal("""{"hatch_handle":{"$step":1,"at":"new_handle"},"loops_source_handles":[[{"$step":0,"at":"new_handle"}]]}""", bench.Engine.Writing.Steps[2].Args!.ToJsonString());
        var map = Json.ReadObject(Path.Combine(bench.Out, "handle_map.json"));
        Assert.Equal("""{"A3":"N0","a5":"N1"}""", map["pairs"]!.ToJsonString());
        Assert.Equal("""{"ops_with_source":2,"ops_with_new_handle":2,"mapped":2}""", map["coverage"]!.ToJsonString());
    }

    [Fact]
    public async Task A_hatch_pattern_reaches_the_engine_as_a_file()
    {
        var bench = new PatchBench();
        await bench.Apply(Make("""
            {"operation":"append_block_entity","args":{"block_name":"DOOR","entity":{"kind":"hatch","pattern_name":"tile","pattern_scale":2,"pattern_type":1,
              "pattern_definitions":[{"angle":0,"base":[10,20],"offset":[0,6],"dashes":[4,-2]},{"angle":1.5707963267948966,"base":[12,20],"offset":[-6,0],"dashes":[]}]}}}
            """), Quick);
        var file = (string)bench.Engine.Writing.Steps[0].Args!["entity"]!["pattern_pat_path"]!;
        Assert.EndsWith("/TILE.pat", file);
        Assert.Equal("*TILE\n0, 0, 0, 0, 3, 2, -1\n90, 1, 0, 0, 3\n", File.ReadAllText(file));
    }

    [Fact]
    public async Task The_same_call_again_changes_nothing()
    {
        var bench = new PatchBench("7F");
        var first = await bench.Apply(Make(Line));
        var drawing = File.ReadAllBytes(bench.Output);
        var again = await bench.Apply(Make(Line));
        Assert.True((bool)again["already_applied"]!);
        again.Remove("already_applied");
        Assert.True(JsonNode.DeepEquals(first, again), again.ToJsonString());
        Assert.Equal(drawing, File.ReadAllBytes(bench.Output));
        Assert.Single(bench.Engine.Orders, o => o.SaveAs is not null);
    }

    [Fact]
    public async Task A_run_cut_off_before_its_drawing_got_its_name_starts_again()
    {
        var bench = new PatchBench();
        await bench.Apply(Make(Line));
        File.Move(bench.Output, Path.Combine(bench.Out, "staged_output.cut.dwg"));
        Assert.Equal("ok", Status(await bench.Apply(Make(Line))));
        Assert.Single(bench.Entities());
    }

    [Theory]
    [InlineData("patch", "it holds the result of a different patch")]
    [InlineData("original", "it holds the result for a drawing with other content")]
    [InlineData("output", "its staged_output.dwg was changed after it was saved")]
    [InlineData("journal", "it holds a staged_output.dwg without the record of how it was made")]
    [InlineData("itself", "the drawing to patch is the result this folder holds")]
    [InlineData("busy", "another run is working in it")]
    public async Task A_folder_with_another_result_is_refused_untouched(string change, string reason)
    {
        var bench = new PatchBench();
        await bench.Apply(Make(Line));
        var patch = Make(change == "patch" ? Line + "," + Line : Line);
        if (change == "original") File.AppendAllText(bench.Drawing, " ");
        if (change == "output") File.AppendAllText(bench.Output, " ");
        if (change == "journal") File.WriteAllText(Path.Combine(bench.Out, "journal.json"), "{}");
        var before = bench.Files();
        using var busy = change == "busy" ? new PatchFolder(bench.Out).Hold() : null;
        var result = await bench.Call("cad.patch_apply_staged", ("patch", patch), ("dwg_path", change == "itself" ? bench.Output : bench.Drawing), ("out_dir", bench.Out));
        busy?.Dispose();
        Assert.Equal("blocked", Status(result));
        Assert.Contains($"nothing was changed: {reason};", (string?)result["reason"]);
        Assert.Null(result["journal"]);
        Assert.Empty(result["artifacts"]!.AsArray());
        Assert.Equal(before, bench.Files());
    }

    [Fact]
    public async Task A_dry_run_into_a_finished_folder_does_not_pass_its_result_off_as_another_patch()
    {
        var bench = new PatchBench();
        await bench.Apply(Make(Line));
        var other = Make(Line + "," + Line);
        await bench.Call("cad.patch_dry_run", ("patch", other), ("out", bench.Out));
        Assert.Equal("blocked", Status(await bench.Apply(other)));
    }

    [Fact]
    public async Task Starting_over_sets_the_old_drawing_aside()
    {
        var bench = new PatchBench();
        await bench.Apply(Make(Line));
        var old = Digest.OfFile(bench.Output);
        var result = await bench.Apply(Make(Line + "," + Line), """{"enabled":true,"resume":false}""");
        Assert.Equal("ok", Status(result));
        Assert.Equal(2, bench.Entities().Count);
        Assert.Contains(old, Directory.GetFiles(bench.Out, "staged_output.*.dwg").Select(Digest.OfFile));
    }

    [Fact]
    public async Task The_answer_and_the_journal_are_kept_as_files()
    {
        var bench = new PatchBench();
        var result = await bench.Apply(Make(Line));
        Assert.True(JsonNode.DeepEquals(result, Json.ReadObject(Path.Combine(bench.Out, "result.json"))));
        var journal = Json.ReadObject((string)result["journal"]!);
        Assert.Equal("ok", (string?)journal["result_status"]);
        Assert.Equal(["validate_patch_schema", "classify_patch_risk", "guards", "resolve_native_write_ops", "pre_inspect", "preconditions", "apply", "post_inspect", "postconditions", "compute_diff", "validate", "original_unchanged_proof"],
            journal["steps"]!.AsArray().Select(s => (string)s!["step"]!));
        Assert.All(result["artifacts"]!.AsArray(), a => Assert.True(File.Exists((string)a!["ref"]!)));
        Assert.Equal(["patch", "ir", "dwg_staged", "ir", "diff", "validation_report"], result["artifacts"]!.AsArray().Select(a => (string)a!["kind"]!));
    }
}
