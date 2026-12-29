using System.Text.Json.Nodes;
using AutocadMcp.Host;
using AutocadMcp.Ir;

namespace AutocadMcp.Tests;

[Trait("needs", "autocad")]
public sealed class ReadingAutocadTests(LiveEngine live) : IClassFixture<LiveEngine>
{
    static CancellationToken Stop => TestContext.Current.CancellationToken;

    public static TheoryData<string> Fixtures => [.. Directory.GetFiles(Repository.At("tests", "fixtures"), "*.dwg").Select(f => Path.GetFileNameWithoutExtension(f)!).Order()];

    async Task<JsonObject> Read(string fixture)
    {
        live.NeedsAutocad();
        var args = new JsonObject { ["dwg"] = Repository.At("tests", "fixtures", fixture + ".dwg"), ["out"] = Path.Combine(live.Folder, $"read {fixture} {Guid.NewGuid():N}") };
        return await Tools.Find("cad.inspect_drawing")!.Answer(args, live.Services, Stop);
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public async Task A_read_drawing_passes_every_check(string fixture)
    {
        var read = await Read(fixture);
        Assert.Equal(fixture is "graph_broken" ? "partial" : "ok", (string?)read["status"]);
        var check = await Tools.Find("cad.validate_ir")!.Answer(new JsonObject { ["run_dir"] = Path.GetDirectoryName((string)read["dwg_graph_ir"]!) }, live.Services, Stop);
        Assert.True((string?)check["status"] == "pass", check["errors"]?.ToJsonString());
    }

    [Fact]
    public async Task A_smoothed_polyline_says_which_vertices_autocad_added()
    {
        var entities = Json.ReadObject((string)(await Read("graph_kinds"))["dwg_graph_ir"]!)["entities"]!.AsArray();
        var added = entities.Where(e => (string?)e!["class"] == "AcDb2dPolyline").Select(e => e!["geometry"]!).ToDictionary(
            g => (string)g["legacy_polyline_type"]!,
            g => string.Join(' ', g["vertices"]!.AsArray().CountBy(v => (string?)v!["vertex_type"] ?? "simple").OrderBy(p => p.Key).Select(p => $"{p.Key}:{p.Value}")));
        Assert.Equal(new()
        {
            ["k2dSimplePoly"] = "simple:3",
            ["k2dFitCurvePoly"] = "curve_fit:4 simple:5",
            ["k2dQuadSplinePoly"] = "spline_control:5 spline_fit:25",
            ["k2dCubicSplinePoly"] = "spline_control:5 spline_fit:17"
        }, added);
    }

    [Fact]
    public async Task A_large_drawing_is_read_whole()
    {
        var read = await Read("native_sample");
        var types = Json.ReadObject((string)read["dwg_graph_ir"]!)["diagnostics"]!["entities_by_type"]!.AsObject().ToDictionary(p => p.Key, p => (int)p.Value!);
        Assert.Equal(new() { ["LINE"] = 16276, ["INSERT"] = 2027, ["POLYLINE"] = 1874, ["ARC"] = 753, ["HATCH"] = 669, ["MTEXT"] = 106, ["CIRCLE"] = 33, ["TEXT"] = 9 }, types);
    }
}
