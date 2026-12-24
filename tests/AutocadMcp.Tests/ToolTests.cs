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
    public async Task An_argument_the_tool_does_not_take_is_refused_by_name()
    {
        var answer = await Server.Envelope("cad.query_entities", new JsonObject { ["ir"] = "x.json", ["sql"] = "select 1", ["layer"] = "A" }, None, Stop);
        Assert.False((bool)answer["ok"]!);
        Assert.StartsWith("unknown args: layer; cad.query_entities takes ir, sql", (string?)answer["error"]);
    }

    [Fact]
    public async Task An_unknown_tool_is_refused() =>
        Assert.Equal("unknown tool: cad.nope", (string?)(await Server.Envelope("cad.nope", [], None, Stop))["error"]);

    [Theory]
    [InlineData("explode")]
    [InlineData("inspect", "--dwg", "a.dwg")]
    [InlineData("status", "--schema-version", "3")]
    [InlineData("query", "--ir", "a.json", "--sql")]
    [InlineData("run", "--o", "inspect.layers")]
    [InlineData("run", "--", "inspect.layers")]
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
    [InlineData("autocad-mcp patch apply-staged --dwg DWG --patch FILE", 1, "patch", "apply-staged", "--help")]
    [InlineData("autocad-mcp registry sync [--check]", 4, "registry", "-h")]
    public async Task A_command_tells_its_options(string usage, int commands, params string[] args)
    {
        using var output = new StringWriter();
        Assert.Equal(0, await CommandLine.Run(args, None, output, output, Stop));
        Assert.Contains(usage, output.ToString());
        Assert.Equal(commands, output.ToString().Split("usage:").Length - 1);
    }

    [Theory]
    [InlineData("MCP server on standard input and output", "--help")]
    [InlineData("  router ", "help")]
    [InlineData("usage: autocad-mcp serve", "serve", "--help")]
    [InlineData("  -ScriptTimeoutMs", "router", "-?")]
    [InlineData("  -WriteMode           what happens to the result; read unless the intent says otherwise: read, write_copy, write_original, live_edit", "help", "router")]
    [InlineData("  cad.validate_ir ", "call", "--help")]
    [InlineData("  op_id ", "call", "cad.run_operation", "--help")]
    [InlineData("usage: autocad-mcp diff", "help", "diff")]
    [InlineData("autocad-mcp 2.", "--version")]
    public async Task Everything_the_program_can_do_can_be_asked(string told, params string[] args)
    {
        using var output = new StringWriter();
        Assert.Equal(0, await CommandLine.Run(args, None, output, output, Stop));
        Assert.Contains(told, output.ToString());
    }

    [Theory]
    [InlineData("standard input", "call", "cad.status", "{bad")]
    [InlineData("none.json", "call", "cad.status", "@none.json")]
    [InlineData("one JSON object", "call", "cad.status", "{}", "{}")]
    [InlineData("unknown tool", "call", "cad.none", "{}")]
    public async Task A_call_that_cannot_be_read_is_answered_not_crashed(string told, params string[] args)
    {
        using var output = new StringWriter();
        Assert.Equal(1, await CommandLine.Run(args, None, output, output, Stop));
        var answer = JsonNode.Parse(output.ToString())!;
        Assert.Equal("error", (string?)answer["status"]);
        Assert.Contains(told, (string?)answer["reason"]);
    }

    [Theory]
    [InlineData("--source", "--highlight")]
    [InlineData("--source-r", "--h")]
    public async Task An_option_may_be_shortened_as_long_as_only_one_begins_so(string source, string marked)
    {
        using var output = new StringWriter();
        Assert.Equal(0, await CommandLine.Run(["visual", source, "none.json", $"{marked}=1A"], None, output, output, Stop));
        Assert.Contains("source_ref not found", output.ToString());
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
