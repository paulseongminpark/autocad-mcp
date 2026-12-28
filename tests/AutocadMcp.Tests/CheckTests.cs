using System.Security.Cryptography;
using System.Text.Json.Nodes;
using AutocadMcp.Host;

namespace AutocadMcp.Tests;

public class CheckTests
{
    static Workspace PatchRun()
    {
        var work = new Workspace();
        var source = StoreData.PathOf("patch_run");
        Directory.CreateDirectory(work.At("post"));
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            FileCopy.ByReading(file, work.At(Path.GetRelativePath(source, file)));
        work.Write("staged_input.dwg", "stub");
        work.Write("staged_output.dwg", "stub");
        return work;
    }

    static Task<JsonObject> Validate(string? ir = null, string? run = null)
    {
        var args = new JsonObject();
        if (ir is not null) args["ir"] = ir;
        if (run is not null) args["run_dir"] = run;
        return StoreData.Call("cad.validate_ir", args);
    }

    static JsonObject Gate(JsonObject report, string id) => (JsonObject)report["gates"]!.AsArray().Single(g => (string?)g!["id"] == id)!;

    static string Status(JsonObject report, string id) => (string)Gate(report, id)["status"]!;

    static JsonObject Drawing(Action<JsonObject>? change = null)
    {
        var ir = new JsonObject
        {
            ["schema"] = "autocad_mcp.dwg_graph_ir.v1",
            ["source"] = new JsonObject { ["dwg_path"] = "C:/run/staging/a.dwg", ["original_path"] = "C:/drawings/a.dwg" },
            ["entities"] = new JsonArray((JsonNode)new JsonObject { ["handle"] = "1" }),
            ["diagnostics"] = new JsonObject { ["entity_count"] = 1 }
        };
        change?.Invoke(ir);
        return ir;
    }

    static async Task<JsonObject> Validated(Workspace work, Action<JsonObject>? change = null) =>
        await Validate(work.Write("dwg_graph_ir.json", Drawing(change).ToJsonString()));

    [Fact]
    public async Task A_complete_patch_run_passes_every_gate_python_passed()
    {
        var work = PatchRun();
        var python = StoreData.Read("patch_run_python.json");
        var report = await Validate(run: work.Root);
        Assert.Equal((string?)python["status"], (string?)report["status"]);
        Assert.Equal(((JsonObject)python["gates"]!).Select(g => (g.Key, (string)g.Value!)),
            report["gates"]!.AsArray().Select(g => ((string)g!["id"]!, (string)g["status"]!)));
        Assert.Equal("autocad_mcp.validation_report.v1", (string?)report["schema"]);
        Assert.Equal(14, (int)report["summary"]!["gates_total"]!);
        Assert.True((bool)report["summary"]!["is_patch_run"]!);
        Assert.Equal(["ir_json", "run_dir", "diff", "patch"], report["artifacts"]!.AsArray().Select(a => (string)a!["kind"]!));
    }

    [Fact]
    public async Task Every_gate_says_its_id_status_and_detail_once()
    {
        var work = PatchRun();
        foreach (var report in new[] { await Validate(run: work.Root), await Validate(work.At("nothing.json")) })
            Assert.All(report["gates"]!.AsArray().Cast<JsonObject>(), gate =>
            {
                Assert.True(gate.ContainsKey("id") && gate.ContainsKey("status") && gate.ContainsKey("detail"));
                Assert.False(gate.ContainsKey("gate") || gate.ContainsKey("message"));
            });
    }

    public static TheoryData<string, string, string, string> Breakage => new()
    {
        { "empty diff", "diff_expected_changes", "fail", "fail" },
        { "diff without id", "cad_diff_schema", "fail", "fail" },
        { "diff with a bad change kind", "cad_diff_schema", "fail", "fail" },
        { "write on the original", "patch_policy", "fail", "fail" },
        { "original changed", "original_dwg_unchanged", "fail", "fail" },
        { "no new drawing", "staged_copy_used", "fail", "fail" },
        { "no journal", "journal_present", "fail", "fail" },
        { "undeclared handle", "no_unrelated_changes", "fail", "partial" },
        { "only table_changes", "diff_expected_changes", "pass", "pass" },
        { "only block_changes", "diff_expected_changes", "pass", "pass" },
        { "only paperspace_changes", "diff_expected_changes", "pass", "pass" },
        { "postcondition fails", "postconditions_met", "fail", "fail" },
        { "postcondition unmeasured", "postconditions_met", "skipped", "partial" },
        { "postcondition holds", "postconditions_met", "pass", "pass" },
    };

    static void Break(Workspace work, string how)
    {
        void Postcondition(string status) => work.Edit("journal.json", d => d["postconditions"] = new JsonArray((JsonNode)new JsonObject
        {
            ["subject"] = "entity_count", ["op"] = "eq", ["value"] = 99, ["actual"] = 2, ["reason"] = "no IR", ["status"] = status
        }));
        switch (how)
        {
            case "empty diff":
                work.Edit("cad_diff.json", d =>
                {
                    d["changed_handles"] = new JsonArray();
                    foreach (var key in (string[])["added", "removed", "modified"]) d["summary"]![key] = 0;
                });
                break;
            case "diff without id": work.Edit("cad_diff.json", d => d.Remove("diff_id")); break;
            case "diff with a bad change kind": work.Edit("cad_diff.json", d => d["changed_handles"]![0]!["change"] = "moved"); break;
            case "write on the original": work.Edit("patch.json", d => d["policy"]!["write_mode"] = "write_original"); break;
            case "original changed": work.Edit("journal.json", d => d["original"]!["sha256_after"] = "0"); break;
            case "no new drawing": File.Move(work.At("staged_output.dwg"), work.At("kept.dwg")); break;
            case "no journal": File.Move(work.At("journal.json"), work.At("journal.off")); break;
            case "undeclared handle":
                work.Edit("patch.json", d => d["operations"]![0]!["args"]!["handle"] = "AA");
                work.Edit("cad_diff.json", d => d["changed_handles"]!.AsArray().Add((JsonNode)new JsonObject { ["handle"] = "BB", ["change"] = "modified" }));
                break;
            case "only table_changes" or "only block_changes" or "only paperspace_changes":
                Break(work, "empty diff");
                work.Edit("cad_diff.json", d => d["summary"]![how["only ".Length..]] = 1);
                break;
            case "postcondition fails": Postcondition("fail"); break;
            case "postcondition unmeasured": Postcondition("not_evaluated"); break;
            case "postcondition holds": Postcondition("pass"); break;
        }
    }

    [Theory]
    [MemberData(nameof(Breakage))]
    public async Task A_broken_patch_run_is_named_by_its_gate(string how, string gate, string status, string verdict)
    {
        var work = PatchRun();
        Break(work, how);
        var report = await Validate(run: work.Root);
        Assert.Equal(status, Status(report, gate));
        Assert.Equal(verdict, (string?)report["status"]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{ not json")]
    [InlineData("[1]")]
    public async Task An_ir_that_cannot_be_read_never_passes(string? content)
    {
        var work = new Workspace();
        if (content is not null) work.Write("ir.json", content);
        var report = await Validate(work.At("ir.json"));
        Assert.Equal("blocked", (string?)report["status"]);
        Assert.Equal("blocked", Status(report, "ir_schema_present"));
        Assert.Contains(work.At("ir.json"), (string)report["errors"]![0]!);
    }

    [Fact]
    public async Task Predicted_propagated_handles_pass_no_unrelated_changes_and_are_recorded()
    {
        var work = PatchRun();
        work.Edit("patch.json", d =>
        {
            d["operations"]![0]!["args"]!["handle"] = "AA";
            d["expected_propagated"] = new JsonArray("bb");
        });
        work.Edit("cad_diff.json", d => d["changed_handles"]!.AsArray().Add((JsonNode)new JsonObject { ["handle"] = "BB", ["change"] = "modified" }));
        var report = await Validate(run: work.Root);
        var gate = Gate(report, "no_unrelated_changes");
        Assert.Equal("pass", (string?)report["status"]);
        Assert.Equal("pass", (string?)gate["status"]);
        Assert.Equal(["BB"], gate["actual"]!["propagated"]!.AsArray().Select(n => (string)n!));
        Assert.Empty(gate["actual"]!["unrelated"]!.AsArray());
        Assert.Contains("1 propagated", (string)gate["detail"]!);
    }

    [Fact]
    public async Task Unpredicted_handles_still_fail_no_unrelated_changes_with_expected_propagated()
    {
        var work = PatchRun();
        work.Edit("patch.json", d =>
        {
            d["operations"]![0]!["args"]!["handle"] = "AA";
            d["expected_propagated"] = new JsonArray("BB");
        });
        work.Edit("cad_diff.json", d =>
        {
            d["changed_handles"]!.AsArray().Add((JsonNode)new JsonObject { ["handle"] = "BB", ["change"] = "modified" });
            d["changed_handles"]!.AsArray().Add((JsonNode)new JsonObject { ["handle"] = "CC", ["change"] = "modified" });
        });
        var report = await Validate(run: work.Root);
        var gate = Gate(report, "no_unrelated_changes");
        Assert.Equal("partial", (string?)report["status"]);
        Assert.Equal("fail", (string?)gate["status"]);
        Assert.Equal(["BB"], gate["actual"]!["propagated"]!.AsArray().Select(n => (string)n!));
        Assert.Equal(["CC"], gate["actual"]!["unrelated"]!.AsArray().Select(n => (string)n!));
    }

    [Fact]
    public async Task A_clean_ir_alone_passes_and_run_folder_gates_are_skipped()
    {
        var work = new Workspace();
        var report = await Validated(work);
        Assert.Equal("pass", (string?)report["status"]);
        Assert.Equal("skipped", Status(report, "required_artifacts_exist"));
        Assert.Equal("ir", (string?)report["subject_ref"]!["kind"]);
    }

    [Fact]
    public async Task The_new_schema_name_is_accepted_and_a_wrong_one_fails()
    {
        var work = new Workspace();
        Assert.Equal("pass", (string?)(await Validated(work, d => d["schema"] = "autocad_mcp.dwg_graph_ir.v1"))["status"]);
        Assert.Equal("fail", Status(await Validated(work, d => d["schema"] = "something.else.v1"), "ir_schema_present"));
    }

    [Fact]
    public async Task A_count_the_entities_do_not_back_fails()
    {
        var work = new Workspace();
        var report = await Validated(work, d =>
        {
            d["diagnostics"] = new JsonObject
            {
                ["entity_count"] = 3,
                ["coverage"] = new JsonObject { ["modelspace_count_from_native"] = 3, ["section_status"] = new JsonObject { ["xrefs"] = "implemented" } }
            };
        });
        Assert.Equal("fail", (string?)report["status"]);
        Assert.Equal("fail", Status(report, "entity_count_consistency"));
        Assert.Equal(2, Gate(report, "no_fake_success")["actual"]!["contradictions"]!.AsArray().Count);
    }

    [Theory]
    [InlineData("same", "pass", "pass")]
    [InlineData("changed", "partial", "partial")]
    [InlineData("unrecorded", "skipped", "partial")]
    public async Task A_drawing_read_in_place_passes_only_while_the_original_is_the_same_bytes(string original, string status, string verdict)
    {
        var work = new Workspace();
        var drawing = work.Write("original.bin", "the drawing");
        var sha = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(drawing)));
        if (original == "changed") work.Write("original.bin", "edited since");
        var report = await Validated(work, d => d["source"] = new JsonObject
        {
            ["dwg_path"] = drawing, ["original_path"] = drawing, ["sha256"] = original == "unrecorded" ? null : sha
        });
        Assert.Equal(status, Status(report, "no_original_write_evidence"));
        Assert.Equal(verdict, (string?)report["status"]);
    }

    [Fact]
    public async Task An_original_that_cannot_be_read_blocks_instead_of_failing_the_call()
    {
        var work = new Workspace();
        var drawing = work.Write("original.bin", "the drawing");
        using var holder = new FileStream(drawing, FileMode.Open, FileAccess.Read, FileShare.None);
        var report = await Validated(work, d => d["source"] = new JsonObject { ["dwg_path"] = drawing, ["original_path"] = drawing, ["sha256"] = "00" });
        Assert.Equal("blocked", Status(report, "no_original_write_evidence"));
        Assert.Equal("blocked", (string?)report["status"]);
    }

    [Fact]
    public async Task A_missing_operation_registry_blocks()
    {
        var work = new Workspace();
        var ir = work.Write("dwg_graph_ir.json", Drawing().ToJsonString());
        var report = await StoreData.Call("cad.validate_ir", new JsonObject { ["ir"] = ir }, new Services(new Home(work.Root), StoreData.Services.Engine));
        Assert.Equal("blocked", Status(report, "registry_status_consistency"));
        Assert.Equal("blocked", (string?)report["status"]);
    }

    [Fact]
    public async Task Something_to_check_is_required() =>
        Assert.Equal("provide at least one of: ir, run_dir, patch, diff", await StoreData.Refused("cad.validate_ir", []));

    [Theory]
    [InlineData("patch", """{"policy":{"write_mode":"write_original"}}""", "patch_policy", "fail")]
    [InlineData("patch", """{"policy":{"staged_copy":true},"target_dwg":{"original_path":"a.dwg","staged_path":"b.dwg"}}""", "patch_policy", "pass")]
    [InlineData("diff", """{"schema":"something_else"}""", "cad_diff_schema", "fail")]
    [InlineData("diff", null, "cad_diff_schema", "fail")]
    public async Task A_patch_or_a_diff_can_be_checked_alone(string kind, string? content, string gate, string verdict)
    {
        var work = new Workspace();
        var file = content is null ? Path.Combine(work.Root, "none.json") : work.Write("alone.json", content);
        Assert.Equal(verdict, Status(await StoreData.Call("cad.validate_ir", new JsonObject { [kind] = file }), gate));
    }
}
