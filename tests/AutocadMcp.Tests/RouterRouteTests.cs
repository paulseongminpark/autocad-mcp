using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using AutocadMcp.Host;

namespace AutocadMcp.Tests;

public sealed class RouterRouteTests
{
    static readonly RouterRoutes Routes = RouterRoutes.Load(Repository("config", "autocad_router_capabilities.json"));

    static string Repository(string folder, string name, [CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "..", "..", folder, name);

    static Task<JsonObject> Select(string intent, string route = "", params string[] missing) => Routes.Select(intent, route, id => Task.FromResult(!missing.Contains(id)));

    [Theory]
    [InlineData("auto", "dwg_truth_autocad")]
    [InlineData("STEP", "solid_brep_occ")]
    [InlineData("ifc_bim_semantic", "ifc_bim_semantic")]
    public async Task An_intent_finds_its_route(string intent, string route)
    {
        var told = await Select(intent);
        Assert.Equal((route, true, false), ((string)told["selected_route"]!, (bool)told["available"]!, (bool)told["fell_back"]!));
    }

    [Fact]
    public async Task A_missing_route_falls_back_in_order()
    {
        var told = await Select("dwg", missing: ["dwg_truth_autocad", "dxf_fast_secondary"]);
        Assert.Equal(("dwg_libredwg_sidecar", true, true), ((string)told["selected_route"]!, (bool)told["available"]!, (bool)told["fell_back"]!));
        Assert.Equal(["dwg_truth_autocad", "dxf_fast_secondary", "dwg_libredwg_sidecar"], told["chain_tried"]!.AsArray().Select(t => (string)t!));
        Assert.False((bool)(await Select("dwg", missing: ["dwg_truth_autocad", "dxf_fast_secondary", "dwg_libredwg_sidecar"]))["available"]!);
    }

    [Fact]
    public async Task A_named_route_is_not_replaced()
    {
        var told = await Select("dwg", "mesh_analysis", "mesh_analysis");
        Assert.Equal(("mesh_analysis", true, false), ((string)told["selected_route"]!, (bool)told["forced"]!, (bool)told["available"]!));
    }

    [Fact]
    public async Task What_has_no_route_is_refused()
    {
        Assert.StartsWith("Intent 'poetry' does not map to any route. Known intents: auto, dwg, ", (await Assert.ThrowsAsync<RouterRefusal>(() => Select("poetry"))).Message);
        Assert.Equal("Unknown route: nowhere", (await Assert.ThrowsAsync<RouterRefusal>(() => Select("dwg", "nowhere"))).Message);
    }
}
