using System.Text.Json.Nodes;
using AutocadMcp.Host;

namespace AutocadMcp.Tests;

public sealed class VerbShapeTests
{
    readonly ShimHome box = new();

    string At(string name) => Path.Combine(box.Root, name);

    [Fact]
    public async Task Validate_wraps_the_report_and_judges_the_folder_of_the_ir()
    {
        box.Write("평면/dwg_graph_ir.json", "{}");
        var (exit, answer) = await box.Command("validate", new() { ["ir"] = At("평면/dwg_graph_ir.json") });
        Assert.Equal(0, exit);
        Assert.Equal("autocad_mcp.cadctl.validate.v1", (string?)answer["schema"]);
        Assert.Equal("ok", (string?)answer["status"]);
        Assert.Equal("autocad_mcp.validation_report.v1", (string?)answer["report"]!["schema"]);
        Assert.Contains(answer["report"]!["artifacts"]!.AsArray(), a => (string?)a!["kind"] == "run_dir");
        var bare = await box.Call("cad.validate_ir", new JsonObject { ["ir"] = At("평면/dwg_graph_ir.json") });
        Assert.Equal("autocad_mcp.validation_report.v1", (string?)bare["schema"]);
        Assert.DoesNotContain(bare["artifacts"]!.AsArray(), a => (string?)a!["kind"] == "run_dir");
    }

    [Fact]
    public async Task Validate_of_a_missing_file_is_blocked()
    {
        var (exit, answer) = await box.Command("validate", new() { ["ir"] = At("없음.json") });
        Assert.Equal((0, "blocked"), (exit, (string?)answer["status"]));
        Assert.Equal($"IR file not found: {At("없음.json")}", (string?)answer["reason"]);
    }

    [Theory]
    [InlineData("cad.query_entities", "sql", "SELECT 1")]
    [InlineData("cad.get_entity", "handle", "1F")]
    [InlineData("cad.anchor_get", "handle", "1F")]
    public async Task A_drawing_given_for_an_IR_is_answered_with_what_makes_one(string tool, string name, string value)
    {
        box.Write("평면.DWG", "AC1032");
        var answer = await box.Call(tool, new JsonObject { ["ir"] = At("평면.DWG"), [name] = value });
        Assert.Equal("error", (string?)answer["status"]);
        Assert.StartsWith($"{At("평면.DWG")} is a drawing; cad.inspect_drawing makes its dwg_graph_ir.json", (string?)answer["reason"]);
    }

    [Fact]
    public async Task Validate_of_a_file_that_cannot_be_read_is_an_error()
    {
        box.Write("broken.json", "{ not json");
        var (exit, answer) = await box.Command("validate", new() { ["ir"] = At("broken.json") });
        Assert.Equal((1, "error"), (exit, (string?)answer["status"]));
        Assert.StartsWith("IR load: ", (string?)answer["reason"]);
        Assert.Equal("fail", (string?)answer["report"]!["status"]);
    }

    [Fact]
    public async Task Diff_without_two_files_is_blocked()
    {
        var (exit, answer) = await box.Command("diff", new() { ["pre_ir"] = "a.json" });
        Assert.Equal((0, "blocked"), (exit, (string?)answer["status"]));
        Assert.Equal("autocad_mcp.cad_diff.v1", (string?)answer["schema"]);
        Assert.Equal("missing required args: post_ir", await box.Refused("cad.diff_before_after", new() { ["pre_ir"] = "a.json" }));
    }

    [Theory]
    [InlineData("""{"dwg":"a.dwg","target_layers":[]}""", "target_layers")]
    [InlineData("""{"dwg":"a.dwg","target_layers":["A","A"]}""", "target_layers")]
    [InlineData("""{"dwg":"a.dwg","target_layers":["A"],"geometry_scope":"x"}""", "geometry_scope")]
    public async Task A_membership_request_that_cannot_run_is_answered_as_blocked(string args, string about)
    {
        var (exit, answer) = await box.Command("membership", JsonNode.Parse(args)!.AsObject());
        Assert.Equal((0, "BLOCKED", false), (exit, (string?)answer["status"], (bool)answer["executed"]!));
        Assert.StartsWith(about, (string?)answer["reason"]);
        Assert.Equal("e2.inspect.xclip_membership", (string?)answer["operation"]);
        Assert.True(answer.ContainsKey("geometry_scope") && answer.ContainsKey("out_dir"));
    }

    [Fact]
    public async Task A_template_without_a_drawing_is_blocked()
    {
        var (exit, answer) = await box.Command("template", new() { ["template_id"] = "maintenance.drawing.purge" });
        Assert.Equal((0, "blocked"), (exit, (string?)answer["status"]));
        Assert.Equal("maintenance.drawing.purge", (string?)answer["template_id"]);
        Assert.True(answer.ContainsKey("staged_copy") && answer.ContainsKey("original_unchanged"));
    }

    [Fact]
    public async Task A_dry_run_without_a_patch_is_rejected_by_the_command_and_refused_by_the_tool()
    {
        var (exit, answer) = await box.Command("patch dry-run", []);
        Assert.Equal((0, "rejected"), (exit, (string?)answer["status"]));
        Assert.Equal("autocad_mcp.cad_patch.dry_run.v1", (string?)answer["schema"]);
        Assert.Equal("missing required args: patch", await box.Refused("cad.patch_dry_run", []));
    }

    [Fact]
    public async Task No_command_is_a_usage_error()
    {
        using var output = new StringWriter();
        using var errors = new StringWriter();
        var exit = await CommandLine.Run([], new Services(new Home(box.Root), null!), output, errors, TestContext.Current.CancellationToken);
        Assert.Equal((2, ""), (exit, output.ToString()));
        Assert.Contains("the following arguments are required: command", errors.ToString());
    }

    [Fact]
    public async Task An_error_status_exits_with_1_for_commands_and_calls()
    {
        box.Write("broken.json", "{ not json");
        var args = new JsonObject { ["ir"] = At("broken.json"), ["sql"] = "select 1" };
        var (exit, answer) = await box.Command("query", args);
        Assert.Equal((1, "error"), (exit, (string?)answer["status"]));
        Assert.Equal(1, (await box.Command("call cad.query_entities", args.DeepClone().AsObject())).Exit);
    }
}
