using System.Security.Cryptography;
using System.Text.Json.Nodes;
using AutocadMcp.Host;

namespace AutocadMcp.Tests;

[Trait("needs", "autocad")]
public sealed class CopiesFromAutocadTests(LiveEngine live) : IClassFixture<LiveEngine>
{
    static readonly string Source = Repository.At("tests", "fixtures", "ole_and_shapes.dwg");
    static readonly string[] Shapes = ["AcDbRegion", "AcDbPlaneSurface", "AcDbExtrudedSurface", "AcDbNurbSurface", "AcDb3dSolid"];

    static Step Copy(JsonArray objects, string? sha256 = null) => new("transform.database.copy_from",
        new JsonObject { ["path"] = Source, ["objects"] = objects, ["sha256"] = sha256 ?? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Source))) });

    static JsonObject Group(string block, params string[] handles) => new() { ["block_name"] = block, ["handles"] = new JsonArray([.. handles.Select(h => (JsonNode)h)]) };

    async Task<JsonObject> Read(string drawing) => (await live.Did(drawing, null, LiveEngine.Make("inspect.database.graph")))["steps"]![0]!["result"]!.AsObject();

    static Dictionary<string, JsonObject> Members(JsonObject ir) => ir["entities"]!.AsArray().Concat(ir["block_definitions"]!.AsArray().SelectMany(b => b!["def_entities"]!.AsArray())).ToDictionary(e => (string)e!["handle"]!, e => e!.AsObject());

    [Fact]
    public async Task What_no_argument_can_describe_arrives_as_it_was()
    {
        var there = await Read(Source);
        bool Wanted(JsonNode? e) => (string)e!["dxf_name"]! is "AcDbOle2Frame" || Shapes.Contains((string)e["dxf_name"]!);
        var entities = there["entities"]!.AsArray().Where(Wanted).ToLookup(e => (string)e!["space"]!, e => (string)e!["handle"]!);
        var sheet = there["block_definitions"]!.AsArray().Single(b => (string)b!["name"]! == "SHEET")!["def_entities"]!.AsArray().Where(Wanted).Select(e => (string)e!["handle"]!);

        var made = live.New("옮김");
        var steps = (await live.Did(live.Blank, made, LiveEngine.Make("write.block.simple_create", """{"name":"SHEET","seed_line":false}"""),
            Copy([Group("", [.. entities["model"]]), Group("*Paper_Space", [.. entities["paper"]]), Group("SHEET", [.. sheet])])))["steps"]!.AsArray();
        var clones = steps[1]!["result"]!["clones"]!.AsArray().ToDictionary(c => (string)c!["source_handle"]!, c => (string)c!["clone_handle"]!);
        Assert.Equal(17, clones.Count);

        var (before, after) = (Members(there), Members(await Read(made)));
        Assert.All(clones, pair => Assert.Equal(Seen(before[pair.Key]), Seen(after[pair.Value])));

        var (was, now) = (await live.Records(Source), await live.Records(made));
        var data = clones.Where(pair => (string)before[pair.Key]["dxf_name"]! == "AcDbOle2Frame" && (string)before[pair.Key]["space"]! != "paper").ToArray();
        Assert.Equal(4, data.Length);
        Assert.All(data, pair => Assert.Equal((49408, Ole(was[pair.Key])), (Ole(now[pair.Value]).Length, Ole(now[pair.Value]))));

        static string Seen(JsonObject e) => new JsonObject(from part in e where part.Key is not ("handle" or "owner_handle" or "layout") select KeyValuePair.Create(part.Key, part.Value?.DeepClone())).ToJsonString();
        static string Ole((string Code, string Value)[] record) => string.Concat(record.Where(pair => pair.Code == "310").Select(pair => pair.Value));
    }

    [Fact]
    public async Task Nothing_is_copied_when_the_file_is_not_the_one_that_was_read() => await Refused(Copy([Group("", "280")], new string('0', 64)), "SOURCE_CHANGED");

    [Theory]
    [InlineData("", "FFFFF", "ENTITY_NOT_FOUND")]
    [InlineData("", "0", "ENTITY_NOT_FOUND")]
    [InlineData("없음", "280", "BLOCK_NOT_FOUND")]
    [InlineData("", "2", "WRONG_OBJECT_TYPE")]
    public async Task What_cannot_be_copied_is_refused(string block, string handle, string code) => await Refused(Copy([Group(block, handle)]), code);

    [Fact]
    public async Task Ole_data_that_a_dxf_file_would_lose_is_refused()
    {
        var file = Path.ChangeExtension(live.New("그림"), ".dxf");
        await live.Did(live.Blank, null, new Step("transform.database.dxf_out", new JsonObject { ["out"] = file }));
        var frame = $"0 OLE2FRAME 5 FFF1 100 AcDbEntity 8 0 100 AcDbOle2Frame 70 2 3 OLE 10 0 20 5 30 0 11 9 21 0 31 0 71 2 72 0 73 1 90 128 310 8055{new string('0', 252)} 1 OLE ".Replace(" ", "\r\n");
        File.WriteAllText(file, File.ReadAllText(file).Replace("\r\nENTITIES\r\n", $"\r\nENTITIES\r\n{frame}"));
        await Refused(new("transform.database.copy_from", new JsonObject { ["path"] = file, ["objects"] = new JsonArray(Group("", "FFF1")) }), "OLE_DATA_NOT_READ");
    }

    async Task Refused(Step step, string code) => Assert.Equal(code, (string?)(await live.Run(live.Blank, live.New("거절"), step))["steps"]![0]!["error_code"]);
}
