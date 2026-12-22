using System.Text.Json.Nodes;

namespace AutocadMcp.Tests;

public sealed class VerbShapeTests : IDisposable
{
    readonly ShimHome box = new();

    public void Dispose() => box.Dispose();

    string At(string name) => Path.Combine(box.Root, name);

    [Fact]
    public async Task Validate_wraps_the_report_and_judges_the_folder_of_the_ir()
    {
        box.Write("평면/dwg_graph_ir.json", "{}");
        var (exit, answer) = await box.Command("validate", new() { ["ir"] = At("평면/dwg_graph_ir.json") });
        Assert.Equal(0, exit);
        Assert.Equal("ariadne.cadctl.validate.v1", (string?)answer["schema"]);
        Assert.Equal("ok", (string?)answer["status"]);
        Assert.Equal("ariadne.validation_report.v1", (string?)answer["report"]!["schema"]);
        Assert.Contains(answer["report"]!["artifacts"]!.AsArray(), a => (string?)a!["kind"] == "run_dir");
        var bare = await box.Call("cad.validate_ir", new JsonObject { ["ir"] = At("평면/dwg_graph_ir.json") });
        Assert.Equal("ariadne.validation_report.v1", (string?)bare["schema"]);
        Assert.DoesNotContain(bare["artifacts"]!.AsArray(), a => (string?)a!["kind"] == "run_dir");
    }

    [Fact]
    public async Task Validate_of_a_missing_file_is_blocked()
    {
        var (exit, answer) = await box.Command("validate", new() { ["ir"] = At("없음.json") });
        Assert.Equal((0, "blocked"), (exit, (string?)answer["status"]));
        Assert.Equal($"IR file not found: {At("없음.json")}", (string?)answer["reason"]);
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
        Assert.Equal("ariadne.cad_diff.v1", (string?)answer["schema"]);
        Assert.Equal("missing required args: post_ir", await box.Refused("cad.diff_before_after", new() { ["pre_ir"] = "a.json" }));
    }

    [Theory]
    [InlineData("""{"dwg":"a.dwg","target_layers":[]}""", "target_layers")]
    [InlineData("""{"dwg":"a.dwg"}""", "target_layers")]
    [InlineData("""{"dwg":"a.dwg","target_layers":["A","A"]}""", "target_layers")]
    [InlineData("""{"dwg":"a.dwg","target_layers":["A"],"geometry_scope":"x"}""", "geometry_scope")]
    public async Task A_membership_request_that_cannot_run_is_answered_as_blocked(string args, string about)
    {
        var (exit, answer) = await box.Command("membership", JsonNode.Parse(args)!.AsObject());
        Assert.Equal((0, "BLOCKED", false), (exit, (string?)answer["status"], (bool)answer["executed"]!));
        Assert.StartsWith(about, (string?)answer["reason"]);
    }

    [Fact]
    public async Task A_template_without_a_drawing_is_blocked()
    {
        var (exit, answer) = await box.Command("template", new() { ["template_id"] = "maintenance.drawing.purge" });
        Assert.Equal((0, "blocked"), (exit, (string?)answer["status"]));
        Assert.Equal("maintenance.drawing.purge", (string?)answer["template_id"]);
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
