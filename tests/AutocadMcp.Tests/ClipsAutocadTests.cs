using System.Text.Json.Nodes;
using AutocadMcp.Host;
using AutocadMcp.Ir;

namespace AutocadMcp.Tests;

[Trait("needs", "autocad")]
public sealed class ClipsAutocadTests(LiveEngine live) : IClassFixture<LiveEngine>
{
    static CancellationToken Stop => TestContext.Current.CancellationToken;

    static readonly string[] Door =
    [
        "_.LINE", "0,0", "10000,5000", "",
        "(command \"_.-BLOCK\" \"DOOR\" \"0,0\" (entlast) \"\")",
        "(command \"_.-INSERT\" \"DOOR\" \"0,0\" 1 1 0)",
        "(command \"_.XCLIP\" (entlast) \"\" \"_New\" \"_Polygonal\" \"0,3500.00077\" \"7766.7,3500\" \"7766.7,0\" \"0,0.00077\" \"\")"
    ];

    async Task<string> Clipped(params string[] more)
    {
        try { _ = live.Services.Home.Autocad.Engine.Version; }
        catch (EngineFailure e) { Assert.Skip(e.Message); }
        var drawing = live.New("clip");
        FileCopy.ByReading(live.Blank, drawing);
        var played = await live.Services.Engine.Play(new Script(drawing, [.. Door, .. more, "_.QSAVE", "QUIT"]) { Writes = true }, Stop);
        Assert.True(played.ExitCode == 0, played.Output);
        return drawing;
    }

    async Task<JsonObject> Insert(string drawing) => Assert.Single(await live.Entities(drawing), e => (string?)e["dxf_name"] == "AcDbBlockReference");

    async Task Keeps(string drawing)
    {
        var clip = (await Insert(drawing))["xclip"]!;
        Assert.Equal((true, 4), ((bool)clip["enabled"]!, clip["boundary"]!.AsArray().Count));
    }

    async Task<JsonObject> Read(string drawing) =>
        await Tools.Find("cad.inspect_drawing")!.Answer(new() { ["dwg"] = drawing, ["out"] = Path.Combine(live.Folder, $"read {Guid.NewGuid():N}") }, live.Services, Stop);

    [Fact]
    public async Task A_clip_with_edges_a_little_off_the_axes_is_read()
    {
        var drawing = await Clipped();
        await Keeps(drawing);
        var read = await Read(drawing);
        Assert.True((string?)read["status"] == "ok", read.ToJsonString());
        Assert.Equal("PRESENT", (string?)Placed(read)["geometry"]!["instance_semantics"]!["xclip"]);
    }

    [Theory]
    [InlineData("dwg")]
    [InlineData("dxf")]
    public async Task A_changed_drawing_keeps_such_a_clip(string kind)
    {
        var changed = Path.ChangeExtension(live.New("changed"), kind);
        await live.Did(await Clipped(), changed, LiveEngine.Line(1));
        await Keeps(changed);
    }

    [Theory]
    [InlineData("save_as", "dwg")]
    [InlineData("dxf_out", "dxf")]
    public async Task A_copy_keeps_such_a_clip(string how, string kind)
    {
        var copy = Path.ChangeExtension(live.New("copy"), kind);
        await live.Did(await Clipped(), null, new Step($"transform.database.{how}", new JsonObject { ["out"] = copy }));
        await Keeps(copy);
    }

    [Fact]
    public async Task A_clip_that_AutoCAD_left_empty_is_named_and_the_block_keeps_its_place()
    {
        var part = live.New("part");
        await Clipped($"(command \"_.-WBLOCK\" \"{part.Replace('\\', '/')}\" \"\" \"0,0\" (entlast) \"\")");
        var read = await Read(part);
        if ((string?)read["status"] == "ok")
        {
            await Keeps(part);
            Assert.Skip("this AutoCAD does not empty the clip");
        }
        Assert.Equal("partial", (string?)read["status"]);
        Assert.EndsWith($"incomplete handles: {(string)Placed(read)["handle"]!}", (string)read["reason"]!);
        Assert.Equal(16, Placed(read)["geometry"]!["definition_to_owner_transform"]!.AsArray().Count);
    }

    static JsonNode Placed(JsonObject read) => Json.ReadObject((string)read["dwg_graph_ir"]!)["entities"]!.AsArray().Single(e => (string?)e!["geometry"]!["kind"] == "block_reference")!;
}
