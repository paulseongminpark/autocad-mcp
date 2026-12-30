using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AutocadMcp.Host;

namespace AutocadMcp.Tests;

[Trait("needs", "autocad")]
public sealed class MultilinesAutocadTests(LiveEngine live) : IClassFixture<LiveEngine>
{
    const string Wall = """
        {"name":"벽 200","description":"설명","filled":true,"fill_color_index":3,"show_miters":true,"start_angle":1,"end_angle":2,
         "start_square_cap":false,"start_round_cap":true,"start_inner_arcs":true,"end_square_cap":true,"end_round_cap":false,"end_inner_arcs":false,
         "elements":[{"offset":100,"color_index":1,"linetype":"GAPS"},{"offset":0,"color_index":0,"linetype":"ByBlock"},{"offset":-100,"color_index":256,"linetype":"ByLayer"}]}
        """;

    const string Shape = """ "closed":false,"style":"벽 200","justification":2,"normal":[0,1,0],"start_caps":false,"end_caps":true """;

    static Step Make(string operation, string args) => LiveEngine.Make(operation, args);

    static readonly Step[] Styles = [Make("write.linetype.create", """{"name":"GAPS","dash_lengths":[3,-1]}"""), Make("write.mlinestyle.create", Wall)];

    async Task<JsonObject> Read(string drawing) => (await live.Did(drawing, null, Make("inspect.database.graph", "{}")))["steps"]![0]!["result"]!.AsObject();

    async Task<JsonObject> With(params Step[] steps)
    {
        var made = live.New("겹선");
        await live.Did(live.Blank, made, steps);
        return await Read(made);
    }

    static void Holds(string given, JsonNode? read)
    {
        foreach (var (name, value) in JsonNode.Parse(given)!.AsObject()) Assert.True(JsonNode.DeepEquals(value, read![name]), $"{name}: {read[name]?.ToJsonString()}");
    }

    [Fact]
    public async Task A_multiline_is_read_back_as_it_was_made()
    {
        var ir = await With([.. Styles, Make("write.entity.mline", $$"""{"points":[[0,5,0],[1000,5,0],[1000,5,900]],"scale":0.5,{{Shape}}}"""),
            Make("write.block.simple_create", """{"name":"문","seed_line":false}"""),
            Make("write.block.append_entity", $$$"""{"block_name":"문","entity":{"kind":"mline","points":[[0,5,0],[1000,5,0]],"scale":0.5,{{{Shape}}}}}""")]);
        Holds(Wall, ir["symbol_tables"]!["mline_styles"]!.AsArray().Single(s => (string)s!["name"]! == "벽 200"));
        Holds($$"""{"style_scale":0.5,{{Shape}}}""", Assert.Single(ir["entities"]!.AsArray()));
        Holds($$"""{"style_scale":0.5,{{Shape}}}""", Assert.Single(ir["block_definitions"]!.AsArray().Single(b => (string)b!["name"]! == "문")!["def_entities"]!.AsArray()));
    }

    [Fact]
    public async Task A_style_that_is_there_changes_only_in_what_is_given()
    {
        var ir = await With([.. Styles, Make("write.mlinestyle.create", """{"name":"벽 200","filled":false,"elements":[{"offset":7,"color_index":5}]}""")]);
        var style = ir["symbol_tables"]!["mline_styles"]!.AsArray().Single(s => (string)s!["name"]! == "벽 200");
        Holds("""{"filled":false,"description":"설명","start_round_cap":true,"elements":[{"offset":7,"color_index":5,"linetype":"ByLayer"}]}""", style);
    }

    [Fact]
    public async Task A_drawing_without_multilines_says_nothing_about_their_styles() =>
        Assert.False((await Read(live.Blank))["symbol_tables"]!.AsObject().ContainsKey("mline_styles"));

    [Fact]
    public async Task A_multiline_that_somebody_cut_says_that_its_fields_do_not_redraw_it()
    {
        var file = Path.ChangeExtension(live.New("잘림"), ".dxf");
        var line = Make("write.entity.mline", """{"points":[[0,0,0],[100,0,0]],"scale":10}""");
        await live.Did(live.Blank, null, line, line, new Step("transform.database.dxf_out", new JsonObject { ["out"] = file }));
        File.WriteAllText(file, new Regex(@"( 74\s+)2(\s+41\s+0\.0\s+41\s+0\.0\s+)75").Replace(File.ReadAllText(file), "${1}4${2}41\r\n30.0\r\n 41\r\n60.0\r\n 75", 1));
        Assert.Equal([false, null], (await Read(file))["entities"]!.AsArray().Select(e => (bool?)e!["redrawable"]));
    }

    [Theory]
    [InlineData("write.entity.mline", """{"points":[[0,0,0],[5,0,0]],"style":"없음"}""", "MLINESTYLE_NOT_FOUND")]
    [InlineData("write.block.append_entity", """{"entity":{"kind":"mline","points":[[0,0,0],[5,0,0]],"style":"없음"}}""", "MLINESTYLE_NOT_FOUND")]
    [InlineData("write.entity.mline", """{"points":[[0,0,0],[5,0,0]],"justification":3}""", "INVALID_ARGUMENT")]
    [InlineData("write.entity.mline", """{"points":[[0,0,0],[5,0,1]]}""", "INVALID_ARGUMENT")]
    [InlineData("write.mlinestyle.create", """{"name":"새것"}""", "MISSING_ARG")]
    [InlineData("write.mlinestyle.create", """{"name":"새것","elements":[{"offset":1,"linetype":"없는 선"}]}""", "LINETYPE_NOT_FOUND")]
    [InlineData("write.mlinestyle.create", """{"name":"새것","elements":[{"offset":1,"true_color":{"r":300,"g":0,"b":0}}]}""", "INVALID_ARGUMENT")]
    public async Task What_cannot_be_made_is_refused(string operation, string args, string code) =>
        Assert.Equal(code, (string?)(await live.Run(live.Blank, live.New("거절"), Make(operation, args)))["steps"]![0]!["error_code"]);
}
