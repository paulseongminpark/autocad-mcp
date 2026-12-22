using System.Text.Json.Nodes;
using AutocadMcp.Host;

namespace AutocadMcp.Tests;

public sealed class RegistryTests : IDisposable
{
    readonly ShimHome box = new();

    public void Dispose() => box.Dispose();

    [Fact]
    public async Task The_totals_count_the_operations_by_family_status_and_need()
    {
        var answer = await box.Call("cad.registry_status");
        Assert.Equal("ariadne.cadctl.registry_coverage.v1", (string?)answer["schema"]);
        Assert.Equal("ok", (string?)answer["status"]);
        Assert.Equal(4, (int)answer["operation_count"]!);
        Assert.Equal(3, (int)answer["wired_count"]!);
        Assert.Equal(1, (int)answer["computed_by_status"]!["blocked"]!);
        Assert.Equal(1, (int)answer["computed_by_family"]!["inspect"]!);
        Assert.Equal(1, (int)answer["computed_by_needs"]!["window"]!);
        Assert.Equal(0, (int)answer["unknown_count"]!);
        Assert.True((bool)answer["consistent"]!);
    }

    [Theory]
    [InlineData("""{"id":"a.b","family":"a","status":"blocked","summary":"s","write_mode":"read"}""", 0)]
    [InlineData("""{"id":"a.b","family":"a","status":"implemented","summary":"s","write_mode":"read","tool":"cad.gone"}""", 0)]
    [InlineData("""{"id":"a.b","family":"a","status":"planned","summary":"s","write_mode":"read"}""", 1)]
    public async Task A_registry_that_contradicts_itself_is_reported(string operation, int unknown)
    {
        box.Registry(operation);
        var answer = await box.Call("cad.registry_status");
        Assert.Equal(unknown, (int)answer["unknown_count"]!);
        Assert.False((bool)answer["consistent"]!);
    }

    [Theory]
    [InlineData("op_id")]
    [InlineData("operation")]
    [InlineData("id")]
    public async Task One_operation_is_explained_with_its_arguments_and_needs(string name)
    {
        var answer = await box.Call("cad.registry_explain", new JsonObject { [name] = "modify.move" });
        Assert.Equal("ariadne.cadctl.registry_explain.v1", (string?)answer["schema"]);
        Assert.Equal("ok", (string?)answer["status"]);
        Assert.Equal("modify.move", (string?)answer["operation"]);
        Assert.Equal("implemented", (string?)answer["registry_operation_status"]);
        var record = answer["record"]!.AsObject();
        Assert.Equal("write_copy", (string?)record["write_mode"]);
        Assert.Equal("""["live_edit"]""", record["also"]!.ToJsonString());
        Assert.Equal("database", (string?)record["needs"]);
        Assert.Equal("handle", (string?)record["args"]!["required"]![0]);
    }

    [Fact]
    public async Task An_operation_served_by_a_tool_lists_the_tool_arguments()
    {
        var record = (await box.Call("cad.registry_explain", new JsonObject { ["op_id"] = "query.entities" }))["record"]!;
        Assert.Equal("cad.query_entities", (string?)record["tool"]);
        Assert.Equal("""["ir","sql"]""", record["tool_args"]!["required"]!.ToJsonString());
    }

    [Fact]
    public async Task An_unknown_operation_is_not_found()
    {
        var answer = await box.Call("cad.registry_explain", new JsonObject { ["op_id"] = "no.such.op" });
        Assert.Equal("not_found", (string?)answer["status"]);
        Assert.Equal("operation 'no.such.op' not found in registry", (string?)answer["reason"]);
        Assert.Equal(4, (int)answer["known_count"]!);
    }

    [Fact]
    public async Task The_whole_list_is_short_rows_sorted_by_id()
    {
        var answer = await box.Call("cad.registry_list");
        Assert.Equal("ok", (string?)answer["status"]);
        Assert.Equal(4, (int)answer["operation_count"]!);
        var rows = answer["operations"]!.AsArray();
        Assert.Equal(["inspect.layers", "live.zoom", "modify.move", "query.entities"], rows.Select(r => (string)r!["id"]!));
        Assert.Equal("window", (string?)rows[1]!["needs"]);
        Assert.Equal("cad.query_entities", (string?)rows[3]!["tool"]);
        Assert.All(rows, r => Assert.Null(r!["summary"]));
    }

    [Theory]
    [InlineData("family", "modify", "modify.move")]
    [InlineData("prefix", "insp", "inspect.layers")]
    public async Task A_narrowed_list_carries_summaries(string argument, string value, string only)
    {
        var answer = await box.Call("cad.registry_list", new JsonObject { [argument] = value });
        var row = Assert.Single(answer["operations"]!.AsArray())!;
        Assert.Equal(only, (string?)row["id"]);
        Assert.NotNull(row["summary"]);
        Assert.Equal(1, (int)answer["operation_count"]!);
        Assert.Equal(4, (int)answer["known_count"]!);
    }

    [Fact]
    public async Task A_family_that_does_not_exist_names_the_ones_that_do()
    {
        var answer = await box.Call("cad.registry_list", new JsonObject { ["family"] = "nope" });
        Assert.Equal("not_found", (string?)answer["status"]);
        Assert.Equal("""["inspect","live","modify","query"]""", answer["families"]!.ToJsonString());
        Assert.Empty(answer["operations"]!.AsArray());
    }

    [Theory]
    [InlineData("--family", "inspect")]
    [InlineData("--prefix", "inspect.")]
    public async Task The_list_command_narrows_with_flags(string flag, string value)
    {
        using var output = new StringWriter();
        using var errors = new StringWriter();
        var exit = await CommandLine.Run(["registry", "list", flag, value], new Services(new Home(box.Root), null!), output, errors, TestContext.Current.CancellationToken);
        Assert.Equal((0, ""), (exit, errors.ToString()));
        var rows = JsonNode.Parse(output.ToString())!["operations"]!.AsArray();
        Assert.NotEmpty(rows);
        Assert.All(rows, row => Assert.StartsWith("inspect.", (string?)row!["id"]));
    }

    [Fact]
    public async Task The_shipped_registry_is_consistent()
    {
        var answer = await box.Call("cad.registry_status", home: new Home(Shipped()));
        Assert.True((bool)answer["consistent"]!);
        Assert.Equal(0, (int)answer["unknown_count"]!);
        Assert.True((int)answer["operation_count"]! > 500);
    }

    static string Shipped()
    {
        for (var at = new DirectoryInfo(AppContext.BaseDirectory); at is not null; at = at.Parent)
            if (File.Exists(Path.Combine(at.FullName, "config", "operations.json"))) return at.FullName;
        throw new FileNotFoundException("no config/operations.json above the tests");
    }
}
