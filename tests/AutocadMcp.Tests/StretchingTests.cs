using System.Text.Json.Nodes;
using AutocadMcp.Host;

namespace AutocadMcp.Tests;

public abstract class Stretching(LiveEngine live, bool asDocument) : HatchDrawing(live, asDocument)
{
    static Step Wall(string from, string to, string layer = "0") => LiveEngine.Make("write.entity.line", $$"""{"layer":"{{layer}}","start":[{{from}},0],"end":[{{to}},0]}""");
    static JsonNode Drawn(int step) => new JsonObject { ["$step"] = step, ["at"] = "handle" };

    static readonly Step[] TwoRooms =
    [
        Wall("0,0", "0,10"), Wall("6,0", "6,10"), Wall("10,0", "10,10"), Wall("0,0", "6,0"), Wall("6,0", "10,0"), Wall("0,10", "6,10"), Wall("6,10", "10,10"),
        Fill("0,0 6,0 6,10 0,10 0,0"), Fill("6,0 10,0 10,10 6,10 6,0"),
        Tie(Made(7), [Drawn(0), Drawn(1), Drawn(3), Drawn(5)]), Tie(Made(8), [Drawn(1), Drawn(2), Drawn(4), Drawn(6)])
    ];

    static Step Stretch(string from, string to, string by, params JsonNode[] handles)
    {
        var args = JsonNode.Parse($$"""{"window":[[{{from}}],[{{to}}]],"translate":[{{by}}]}""")!.AsObject();
        if (handles.Length > 0) args["handles"] = new JsonArray(handles);
        return new("modify.entity.stretch", args);
    }

    static (int Moved, int Stretched, int Locked) Told(JsonObject body, int step) =>
        body["steps"]![step]!["result"] is var said ? (said!["moved"]!.AsArray().Count, said["stretched"]!.AsArray().Count, said["locked"]!.AsArray().Count) : default;

    async Task<(double Left, double Right, bool Tied)[]> Rooms(string drawing) =>
        [.. (await Live.Entities(drawing)).Where(e => (string)e["dxf_name"]! == "AcDbHatch").Select(e => (Spans(e)[0].Left, Spans(e)[0].Right, (bool)e["is_associative"]!))];

    [Theory]
    [InlineData(-4)]
    [InlineData(2.5)]
    public async Task Rooms_on_both_sides_keep_their_hatches_when_a_wall_is_stretched(double by)
    {
        var saved = Live.New("늘림");
        var body = await Did(Live.Blank, saved, [.. TwoRooms, Stretch("5.9,-1", "6.1,11", $"{by},0")]);
        Assert.Empty(Lost(body));
        Assert.Equal((1, 4, 0), Told(body, TwoRooms.Length));
        Assert.Equal([(0, 6 + by, true), (6 + by, 10, true)], await Rooms(saved));
    }

    [Fact]
    public async Task A_wall_that_moves_alone_opens_the_room_it_leaves()
    {
        var saved = Live.New("혼자");
        Assert.Single(Lost(await Did(Live.Blank, saved, [.. TwoRooms, new("modify.entity.transform", new JsonObject { ["handle"] = Drawn(1), ["translate"] = new JsonArray(2, 0, 0) })])));
        Assert.Equal([(0, 6, false), (8, 10, true)], await Rooms(saved));
    }

    [Fact]
    public async Task A_room_that_lies_in_the_rectangle_moves_with_its_hatch()
    {
        var saved = Live.New("통째");
        var body = await Did(Live.Blank, saved, Chain("0,0 4,0 4,4 0,4", true), Fill("0,0 4,0 4,4 0,4 0,0"), Tie(Made(1), [Made(0)]), Stretch("5,5", "-1,-1", "7,0"));
        Assert.Equal((2, 0, 0), Told(body, 3));
        Assert.Equal([(7, 11, true)], await Rooms(saved));
    }

    [Fact]
    public async Task Only_what_shows_and_is_not_locked_is_stretched()
    {
        var saved = Live.New("잠김");
        var body = await Did(Live.Blank, saved, Wall("0,0", "10,0"), Wall("0,1", "10,1", "LOCKED"), Wall("0,2", "10,2", "OFF"), Wall("0,3", "10,3", "FROZEN"),
            LiveEngine.Make("write.layer.create", """{"name":"LOCKED","locked":true}"""), LiveEngine.Make("write.layer.create", """{"name":"OFF","off":true}"""), LiveEngine.Make("write.layer.create", """{"name":"FROZEN","frozen":true}"""),
            Stretch("9,-1", "11,4", "5,0"));
        Assert.Equal((0, 1, 1), Told(body, 7));
        Assert.Equal([15, 10, 10, 10], (await Live.Entities(saved)).Select(e => (double)e["end"]![0]!));
    }

    [Fact]
    public async Task Named_objects_are_stretched_and_the_others_stay()
    {
        var saved = Live.New("고름");
        await Did(Live.Blank, saved, Wall("0,0", "10,0"), Wall("0,1", "10,1"), Stretch("9,-1", "11,4", "5,0", Drawn(1)));
        Assert.Equal([10, 15], (await Live.Entities(saved)).Select(e => (double)e["end"]![0]!));
    }

    [Fact]
    public async Task A_circle_moves_only_when_its_center_is_in_the_rectangle()
    {
        var saved = Live.New("원");
        await Did(Live.Blank, saved, Add("""{"kind":"circle","center":[0,0,0],"radius":3}"""), Stretch("2,-1", "4,1", "5,0"), Stretch("-1,-1", "1,1", "0,5"));
        Assert.Equal([0, 5, 0], (await Live.Entities(saved)).Single()["center"]!.AsArray().Select(v => (double)v!));
    }

    [Fact]
    public async Task A_dimension_follows_the_wall_end_that_is_stretched()
    {
        var saved = Live.New("치수");
        Assert.Empty(Lost(await Did(Repository.At("tests", "fixtures", "associations_seed.dwg"), saved, Stretch("39,-1", "41,1", "2,0"))));
        var dimension = (await Live.Entities(saved)).Single(e => (string)e["handle"]! == "29F");
        Assert.Equal((30, 42), (Math.Round((double)dimension["xline1_point"]![0]!, 6), Math.Round((double)dimension["xline2_point"]![0]!, 6)));
    }

    [Fact]
    public async Task A_rectangle_has_two_corners()
    {
        var body = await Live.Run(new Order(Live.Blank, [LiveEngine.Make("modify.entity.stretch", """{"window":[[0,0]],"translate":[1,0]}""")], Live.New("모서리")));
        Assert.Equal("INVALID_ARGUMENT", (string?)body["error_code"] ?? (string?)body["steps"]![0]!["error_code"]);
    }
}

public sealed class StretchingTests(LiveEngine live) : Stretching(live, false);

public sealed class StretchingInADocumentTests(LiveEngine live) : Stretching(live, true);
