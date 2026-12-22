using System.Text.Json.Nodes;
using AutocadMcp.Host;

namespace AutocadMcp.Tests;

public class ToolTests
{
    static CancellationToken Stop => TestContext.Current.CancellationToken;
    static readonly Services None = new(new Home(AppContext.BaseDirectory), new NoEngine());

    [Fact]
    public void Every_tool_has_its_own_name() => Assert.Equal(Tools.All.Length, Tools.All.Select(t => t.Name).Distinct().Count());

    [Fact]
    public async Task A_missing_argument_is_refused_by_name()
    {
        var answer = await Server.Envelope("cad.query_entities", new JsonObject { ["ir"] = "x.json" }, None, Stop);
        Assert.False((bool)answer["ok"]!);
        Assert.Equal("missing required args: sql", (string?)answer["error"]);
    }

    [Fact]
    public async Task An_unknown_tool_is_refused() =>
        Assert.Equal("unknown tool: cad.nope", (string?)(await Server.Envelope("cad.nope", [], None, Stop))["error"]);

    [Theory]
    [InlineData("explode")]
    [InlineData("inspect", "--dwg", "a.dwg")]
    [InlineData("status", "--schema-version", "3")]
    [InlineData("query", "--ir", "a.json", "--sql")]
    public async Task A_wrong_command_line_exits_with_2(params string[] args)
    {
        using var output = new StringWriter();
        using var errors = new StringWriter();
        Assert.Equal(2, await CommandLine.Run(args, None, output, errors, Stop));
        Assert.Contains("usage:", errors.ToString());
    }

    [Theory]
    [InlineData("autocad-mcp run --op OP_ID", 1, "run", "--help")]
    [InlineData("autocad-mcp run --op OP_ID", 1, "run", "--op", "inspect.layers", "-h")]
    [InlineData("autocad-mcp patch apply-staged --dwg DWG_PATH --patch FILE", 1, "patch", "apply-staged", "--help")]
    [InlineData("autocad-mcp registry sync [--check]", 4, "registry", "-h")]
    public async Task A_command_tells_its_options(string usage, int commands, params string[] args)
    {
        using var output = new StringWriter();
        Assert.Equal(0, await CommandLine.Run(args, None, output, output, Stop));
        Assert.Contains(usage, output.ToString());
        Assert.Equal(commands, output.ToString().Split("usage:").Length - 1);
    }

    [Fact]
    public async Task A_list_on_the_command_line_is_split_at_commas()
    {
        using var output = new StringWriter();
        Assert.Equal(0, await CommandLine.Run(["visual", "--source-ref", "none.json", "--highlight-handles", "1A, 2B"], None, output, output, Stop));
        Assert.Contains("source_ref not found", output.ToString());
    }

    [Fact]
    public async Task An_unknown_tool_is_named_in_the_answer()
    {
        var answer = await Server.Envelope("cad.nothing", [], None, Stop);
        Assert.Equal(("cad.nothing", "unknown tool: cad.nothing", false), ((string?)answer["tool"], (string?)answer["error"], (bool)answer["ok"]!));
    }
}
