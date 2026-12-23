using System.Globalization;
using System.Text.Json.Nodes;
using AutocadMcp.Host;

namespace AutocadMcp.Tests;

[Trait("needs", "autocad")]
public sealed class HatchTiesTests(LiveEngine live) : IClassFixture<LiveEngine>
{
    static readonly string Seed = Repository.At("tests", "fixtures", "hatches_seed.dwg");

    static Step Move(string handle, double x, double y) => LiveEngine.Make("modify.entity.transform", string.Create(CultureInfo.InvariantCulture, $$"""{"handle":"{{handle}}","translate":[{{x}},{{y}},0]}"""));
    static Step Add(string entity) => LiveEngine.Make("write.block.append_entity", $$"""{"entity":{{entity}}}""");
    static Step Tie(string hatch, params string[][] sources) => new("write.block.relink_hatch_assoc", new JsonObject
    {
        ["hatch_handle"] = hatch,
        ["loops_source_handles"] = new JsonArray([.. sources.Select(s => new JsonArray([.. s.Select(h => (JsonNode)h)]))])
    });

    static string Boundary(JsonNode hatch) => string.Join(" | ", hatch["loops"]!.AsArray().Select(l => $"{l!["loop_type"]}: {string.Join(' ', (l["vertices"] ?? l["edges"])!.AsArray().Select(v => v!["point"]?.ToJsonString() ?? (string)v["type"]!))}"));

    static string[] Sources(JsonNode hatch) => [.. (hatch["assoc_source_handles"] as JsonArray ?? []).SelectMany(l => l!.AsArray()).Select(h => (string)h!).Order()];

    async Task<JsonObject> Hatch(string drawing, string? handle = null) =>
        (await live.Entities(drawing)).Single(e => (string)e["dxf_name"]! == "AcDbHatch" && (handle is null || (string)e["handle"]! == handle));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_hatch_follows_lines_that_cross(bool asDocument)
    {
        var saved = live.New("따라옴");
        await live.Did(new Order(Seed, [Move("2DB", -4, 0)], saved) { AsDocument = asDocument });
        var hatch = await Hatch(saved, "2E4");
        Assert.Equal("7: [6,10,0] [0,10,0] [0,0,0] [6,0,0] [6,10,0]", Boundary(hatch));
        Assert.True((bool)hatch["is_associative"]!);
    }

    [Fact]
    public async Task A_hatch_whose_boundary_opens_keeps_its_shape_and_lets_go()
    {
        var saved = live.New("열림");
        await live.Did(Seed, saved, Move("2DB", 40, 0));
        var hatch = await Hatch(saved, "2E4");
        Assert.Equal("7: [10,10,0] [0,10,0] [0,0,0] [10,0,0] [10,10,0]", Boundary(hatch));
        Assert.False((bool)hatch["is_associative"]!);
    }

    [Fact]
    public async Task A_hatch_tied_to_lines_and_an_arc_keeps_the_kind_of_its_boundary()
    {
        var drawing = live.New("선과호");
        await live.Did(live.Blank, drawing,
            Add("""{"kind":"line","start":[0,0,0],"end":[10,0,0]}"""),
            Add("""{"kind":"arc","center":[10,5,0],"radius":5,"start_angle":-1.5707963267948966,"end_angle":1.5707963267948966}"""),
            Add("""{"kind":"line","start":[10,10,0],"end":[0,10,0]}"""),
            Add("""{"kind":"line","start":[0,10,0],"end":[0,0,0]}"""),
            Add("""{"kind":"hatch","pattern_name":"ANSI31","loops":[{"loop_type":7,"vertices":[{"point":[0,0]},{"point":[10,0],"bulge":1},{"point":[10,10]},{"point":[0,10]}]}]}"""));
        var kinds = (await live.Entities(drawing)).ToLookup(e => (string)e["dxf_name"]! == "AcDbHatch", e => (string)e["handle"]!);
        var tied = live.New("이음");
        await live.Did(drawing, tied, Tie(kinds[true].Single(), [.. kinds[false]]));
        var hatch = await Hatch(tied);
        Assert.StartsWith("7: ", Boundary(hatch));
        Assert.Equal(kinds[false].Order(), Sources(hatch));
    }

    [Theory]
    [InlineData(1e-3)]
    [InlineData(1)]
    [InlineData(1e5)]
    public async Task A_boundary_of_any_size_is_followed_with_its_small_islands(double size)
    {
        string At(double value) => (value * size).ToString("R", CultureInfo.InvariantCulture);
        string Line(double a, double b, double c, double d) => $$"""{"kind":"line","start":[{{At(a)}},{{At(b)}},0],"end":[{{At(c)}},{{At(d)}},0]}""";
        var drawing = live.New("크기");
        await live.Did(live.Blank, drawing,
            Add(Line(-1, 0, 11, 0)), Add(Line(10, -1, 10, 11)), Add(Line(11, 10, -1, 10)), Add(Line(0, 11, 0, -1)), Add($$"""{"kind":"circle","center":[{{At(5)}},{{At(5)}},0],"radius":{{At(0.02)}}}"""),
            Add($$"""{"kind":"hatch","pattern_name":"SOLID","is_solid_fill":true,"loops":[{"loop_type":7,"vertices":[{"point":[0,0]},{"point":[{{At(10)}},0]},{"point":[{{At(10)}},{{At(10)}}]},{"point":[0,{{At(10)}}]}]},{"loop_type":22,"vertices":[{"point":[{{At(4.98)}},{{At(5)}}],"bulge":1},{"point":[{{At(5.02)}},{{At(5)}}],"bulge":1}]}]}"""));
        var kinds = (await live.Entities(drawing)).ToLookup(e => (string)e["dxf_name"]! == "AcDbHatch", e => (string)e["handle"]!);
        var (sides, moved) = (kinds[false].ToArray(), live.New("옮김"));
        await live.Did(drawing, moved, Tie(kinds[true].Single(), sides[..4], sides[4..]), Move(sides[1], -4 * size, 0));
        var hatch = await Hatch(moved);
        Assert.Equal(sides.Order(), Sources(hatch));
        Assert.Equal(6, hatch["loops"]![0]!["vertices"]!.AsArray().Max(v => (double)v!["point"]![0]!) / size, 6);
        Assert.Equal(2, hatch["loops"]!.AsArray().Count);
    }

    [Fact]
    public async Task Sources_that_close_nothing_leave_the_hatch_as_it_was()
    {
        var saved = live.New("그대로");
        var body = await live.Run(new Order(Seed, [Tie("2E4", ["2DA", "2DB"]), Move("2DC", 0, 1)], saved) { CarryOn = true });
        Assert.Equal("ASSOC_RELINK_INSERT_LOOP_FAILED", (string?)body["steps"]![0]!["error_code"]);
        var hatch = await Hatch(saved, "2E4");
        Assert.Equal(["2DA", "2DB", "2DC", "2DD"], Sources(hatch));
        Assert.Equal("7: [10,11,0] [0,11,0] [0,0,0] [10,0,0] [10,11,0]", Boundary(hatch));
    }
}
