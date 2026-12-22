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

    sealed class NoEngine : IEngine
    {
        public Task<Answer> Run(Order order, CancellationToken stop) => throw new InvalidOperationException("no engine in this test");
        public Task<Played> Play(Script script, CancellationToken stop) => throw new InvalidOperationException("no engine in this test");
    }
}
