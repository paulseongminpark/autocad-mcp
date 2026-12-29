using System.Text.Json.Nodes;
using AutocadMcp.Host;

namespace AutocadMcp.Tests;

[Trait("needs", "autocad")]
public sealed class FirstReadAutocadTests(LiveEngine live) : IClassFixture<LiveEngine>
{
    [Theory]
    [InlineData("graph_kinds", false)]
    [InlineData("every_kind", false)]
    [InlineData("associations_seed", false)]
    [InlineData("graph_kinds", true)]
    [InlineData("every_kind", true)]
    public async Task A_new_console_reads_a_dxf_that_counts_no_instances_as_well_as_the_dxf_of_autocad(string fixture, bool asDocument)
    {
        var (counted, uncounted) = (Path.ChangeExtension(live.New("counted"), ".dxf"), Path.ChangeExtension(live.New("uncounted"), ".dxf"));
        await live.Did(Repository.At("tests", "fixtures", $"{fixture}.dwg"), null, new Step("transform.database.dxf_out", new JsonObject { ["out"] = counted }));
        Assert.True(Dxf.ForgetInstances(counted, uncounted) > 0);
        Assert.Equal(await Entities(live, counted, asDocument), await Entities(new LiveEngine(1), uncounted, asDocument));
    }

    static async Task<string> Entities(LiveEngine engine, string drawing, bool asDocument)
    {
        var graph = (await engine.Did(new Order(drawing, [LiveEngine.Make("inspect.database.graph")]) { AsDocument = asDocument }))["steps"]![0]!["result"]!;
        return $"{graph["entities"]!.ToJsonString()} {graph["block_definitions"]!.ToJsonString()}";
    }
}
