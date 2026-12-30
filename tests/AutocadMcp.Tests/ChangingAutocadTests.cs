using System.Text.Json.Nodes;
using AutocadMcp.Host;

namespace AutocadMcp.Tests;

[Trait("needs", "autocad")]
public sealed class ChangingAutocadTests(LiveEngine live) : IClassFixture<LiveEngine>
{
    static Step Make(string operation, string args = "{}") => LiveEngine.Make(operation, args);

    async Task<string> With(params Step[] steps)
    {
        var made = live.New("바탕");
        await live.Did(live.Blank, made, steps);
        return made;
    }

    async Task<JsonNode> Refused(string drawing, string code, Step step)
    {
        var body = await live.Run(drawing, live.New("거절"), step);
        Assert.Equal((code, null), ((string?)body["steps"]![0]!["error_code"], body["saved"]));
        return body;
    }

    [Fact]
    public async Task An_erased_dimension_leaves_a_drawing_that_is_saved()
    {
        var drawing = await With(LiveEngine.Line(1), Make("write.entity.dim.aligned", """{"xline1":[0,0,0],"xline2":[10,0,0],"dim_line":[5,3,0]}"""));
        var dimension = (string)(await live.Entities(drawing)).Single(e => (string)e["dxf_name"]! == "AcDbAlignedDimension")["handle"]!;
        var erased = live.New("지움");
        await live.Did(drawing, erased, Make("modify.entity.erase", $$"""{"handle":"{{dimension}}"}"""));
        Assert.Equal("AcDbLine", (string)Assert.Single(await live.Entities(erased))["dxf_name"]!);
    }

    [Theory]
    [InlineData("a*b", "InvalidInput")]
    [InlineData("<x>", "InvalidInput")]
    [InlineData("*U9", "InvalidInput")]
    [InlineData("문", "DuplicateRecordName")]
    public async Task A_drawing_comes_in_as_a_block_only_under_a_new_valid_name(string name, string code)
    {
        var drawing = await With(Make("write.block.simple_create", """{"name":"문"}"""));
        await Refused(drawing, code, new("transform.database.insert_block", new JsonObject { ["name"] = name, ["path"] = live.Blank }));
    }

    [Theory]
    [InlineData("Pile Detail.dwg")]
    [InlineData("Exterior Elevations.dwg")]
    public async Task A_drawing_with_leaders_that_have_no_text_comes_in_as_a_block(string part) =>
        await With(new Step("transform.database.insert_block", new JsonObject { ["name"] = "part", ["path"] = live.Sample("Sheet Sets", "Architectural", "Res", part) }));

    [Fact]
    public async Task A_block_is_inserted_by_the_base_point_it_was_created_with()
    {
        var drawing = await With(Make("write.block.simple_create", """{"name":"문","seed_line":false,"origin":[5,5,0]}"""),
            Make("write.block.append_entity", """{"block_name":"문","entity":{"kind":"line","start":[5,5,0],"end":[15,25,0]}}"""), Make("write.block.insert", """{"name":"문","position":[100,0,0]}"""));
        var insert = Assert.Single(await live.Entities(drawing));
        Assert.Equal("[100,0,0,110,20,0]", insert["bbox"]!.ToJsonString());
    }

    [Theory]
    [InlineData("write.block.insert", """{"name":"*Model_Space"}""")]
    [InlineData("write.entity.blockref", """{"name":"*Paper_Space","position":[0,0,0]}""")]
    [InlineData("write.block.append_entity", """{"block_name":"문","entity":{"kind":"block_reference","block_name":"문"}}""")]
    [InlineData("write.block.append_entity", """{"block_name":"문","entity":{"kind":"block_reference","block_name":"문틀"}}""")]
    public async Task Nothing_can_be_inserted_into_itself(string operation, string args)
    {
        var drawing = await With(Make("write.block.simple_create", """{"name":"문"}"""), Make("write.block.simple_create", """{"name":"문틀"}"""),
            Make("write.block.append_entity", """{"block_name":"문틀","entity":{"kind":"block_reference","block_name":"문"}}"""));
        await Refused(drawing, "SelfReference", Make(operation, args));
    }

    [Theory]
    [InlineData("CTAB", "Model")]
    [InlineData("CECOLOR", "BYLAYER")]
    [InlineData("LTSCALE", "1")]
    public async Task A_system_variable_is_read_wherever_it_is_kept(string name, string value) =>
        Assert.Equal(value, (await live.Did(live.Blank, null, Make("inspect.database.sysvar", $$"""{"name":"{{name}}"}""")))["steps"]![0]!["result"]!["value"]!.ToString());

    [Fact]
    public async Task A_console_loads_the_engine_by_its_own_settings_and_not_by_the_users()
    {
        var steps = (await live.Did(live.Blank, null, Make("inspect.database.sysvar", """{"name":"SECURELOAD"}"""), Make("inspect.database.sysvar", """{"name":"TRUSTEDPATHS"}""")))["steps"]!;
        var home = live.Services.Home;
        Assert.Equal("1", steps[0]!["result"]!["value"]!.ToString());
        Assert.Equal(Path.GetFullPath(home.Autocad.Engine.Unpack(home.Local)), Path.GetFullPath((string)steps[1]!["result"]!["value"]!), ignoreCase: true);
    }

    [Fact]
    public async Task A_dynamic_block_with_constraints_takes_a_new_width()
    {
        var sample = live.Sample("ko-KR", "Dynamic Blocks", "Architectural - Metric.dwg");
        var listed = await live.Did(sample, null, Make("inspect.dynblock.references", """{"dynamic_only":true}"""));
        var doors = listed["steps"]![0]!["result"]!["references"]!.AsArray().Where(r => r!["properties"]!.AsArray().Any(p => (string)p!["name"]! == "Width" && !(bool)p["read_only"]!)).Select(r => (string)r!["handle"]!).ToArray();
        Assert.NotEmpty(doors);
        var saved = live.New("문 폭");
        var body = await live.Did(sample, saved, [.. doors.Select(d => Make("write.dynblock.property", $$"""{"handle":"{{d}}","property_name":"Width","value":750}"""))]);
        var read = await live.Did(saved, null, [.. doors.Select(d => Make("inspect.entity.geomextents", $$"""{"handle":"{{d}}"}"""))]);
        foreach (var (said, kept) in body["steps"]!.AsArray().Zip(read["steps"]!.AsArray()))
            Assert.Equal(said!["result"]!["bbox_after"]!.AsArray().Select(v => (double)v!), ((string[])["min", "max"]).SelectMany(c => kept!["result"]![c]!.AsArray().Select(v => (double)v!)), (a, b) => Math.Abs(a - b) < 1e-6);
    }

    [Fact]
    public async Task A_linetype_keeps_the_length_of_its_pattern()
    {
        var drawing = await With(Make("write.linetype.create", """{"name":"중심","dash_lengths":[12,-3,2,-3]}"""));
        var linetypes = (await live.Did(drawing, null, Make("inspect.database.graph")))["steps"]![0]!["result"]!["symbol_tables"]!["linetypes"]!.AsArray();
        Assert.Equal(20, (double)linetypes.Single(l => (string)l!["name"]! == "중심")!["pattern_length"]!);
        await Refused(live.Blank, "INVALID_ARGUMENT", Make("write.linetype.create", """{"name":"긴것","dash_lengths":[1,-1,1,-1,1,-1,1,-1,1,-1,1,-1,1]}"""));
    }

    [Fact]
    public async Task A_parameter_named_without_an_expression_keeps_its_own()
    {
        var drawing = await With(Make("define.parameter.merge", """{"name":"폭","expression":"900"}"""));
        var body = await live.Did(drawing, null, Make("define.parameter.merge", """{"name":"폭"}"""));
        Assert.Equal(("900", false), ((string)body["steps"]![0]!["result"]!["expression"]!, (bool)body["steps"]![0]!["result"]!["created"]!));
    }
}
