using System.Text.Json.Nodes;
using AutocadMcp.Host;

namespace AutocadMcp.Tests;

[Trait("needs", "autocad")]
public sealed class OleFramesAutocadTests(LiveEngine live) : IClassFixture<LiveEngine>
{
    static readonly string Source = Repository.At("tests", "fixtures", "ole_and_shapes.dwg");

    [Theory]
    [InlineData("modify.entity.transform", """{"handle":"280","translate":[10,3,1]}""", "[[10,23,1],[50,23,1],[10,3,1],[50,3,1]]")]
    [InlineData("modify.entity.transform", """{"handle":"280","scale":2,"pivot":[40,0,0],"translate":[1,0,0]}""", "[[-39,40,0],[41,40,0],[-39,0,0],[41,0,0]]")]
    [InlineData("modify.entity.transform", """{"handle":"29F","translate":[10,3,0]}""", "[[30,43,0],[70,43,0],[30,23,0],[70,23,0]]")]
    [InlineData("modify.entity.copy_transformed", """{"handle":"280","translate":[10,3,0]}""", "[[10,23,0],[50,23,0],[10,3,0],[50,3,0]]")]
    [InlineData("modify.entity.stretch", """{"window":[[-1,-1,0],[41,21,0]],"translate":[10,0,0]}""", "[[10,20,0],[50,20,0],[10,0,0],[50,0,0]]")]
    public async Task A_frame_moves_with_its_data(string operation, string args, string corners)
    {
        var saved = live.New("로고");
        var before = await Frames(Source);
        var made = (await live.Did(Source, saved, LiveEngine.Make(operation, args)))["steps"]![0]!["result"]!;
        var after = await Frames(saved);
        var handle = made["handle"] is { } given ? (string)given! : (string)Assert.Single(made["moved"]!.AsArray())!;
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(corners), after[handle].Corners), after[handle].Corners.ToJsonString());
        Assert.Equal(before[operation.Contains("copy") ? "280" : handle].Data, after[handle].Data);
        Assert.Equal(2 * (24704 - 128), after["280"].Data.Length);
        Assert.All(before.Where(frame => frame.Key != handle), frame => Assert.Equal((frame.Value.Corners.ToJsonString(), frame.Value.Data), (after[frame.Key].Corners.ToJsonString(), after[frame.Key].Data)));
    }

    [Theory]
    [InlineData("modify.entity.transform", """{"handle":"280","rotate":1}""", "OLE_NOT_TURNED")]
    [InlineData("modify.entity.transform", """{"handle":"280","scale":-1}""", "OLE_NOT_TURNED")]
    [InlineData("modify.entity.copy_transformed", """{"handle":"280","rotate":1}""", "OLE_NOT_TURNED")]
    [InlineData("modify.entity.explode", """{"handle":"284"}""", "OLE_DATA_LOST")]
    public async Task What_a_frame_cannot_do_is_refused(string operation, string args, string code)
    {
        var body = await live.Run(Source, live.New("거절"), LiveEngine.Make(operation, args));
        Assert.Equal((code, null), ((string?)body["steps"]![0]!["error_code"], body["saved"]));
    }

    [Fact]
    public async Task A_window_far_from_a_frame_leaves_it_alone()
    {
        var made = (await live.Did(Source, live.New("멀리"), LiveEngine.Make("modify.entity.stretch", """{"window":[[-1,-1,0],[1,1,0]],"translate":[10,0,0],"handles":["282"]}""")))["steps"]![0]!["result"]!;
        Assert.Equal((0, 0), (made["moved"]!.AsArray().Count, made["stretched"]!.AsArray().Count));
    }

    async Task<Dictionary<string, (JsonNode Corners, string Data)>> Frames(string drawing)
    {
        var records = await live.Records(drawing);
        return (await live.Entities(drawing)).Where(e => (string)e["dxf_name"]! == "AcDbOle2Frame").ToDictionary(e => (string)e["handle"]!, e => (e["frame_corners"]!.DeepClone(), Data(records[(string)e["handle"]!])));

        static string Data((string Code, string Value)[] record) => string.Concat(string.Concat(record.Where(pair => pair.Code == "310").Select(pair => pair.Value)).Skip(2 * 128));
    }
}
