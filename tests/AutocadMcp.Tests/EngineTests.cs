using System.Text.Json.Nodes;
using AutocadMcp.Host;

namespace AutocadMcp.Tests;

public sealed class LiveEngine
{
    public LiveEngine() : this(2) { }

    public string Folder { get; } = Scratch.New("엔진");
    public Services Services { get; }

    internal LiveEngine(int seats)
    {
        var home = new Home(Repository.Root, Path.Combine(Folder, "local"));
        Services = new(home, new Consoles(home, seats));
    }

    public string Blank => Repository.At("tests", "fixtures", "blank_seed.dwg");

    public void NeedsAutocad()
    {
        try { _ = Services.Home.Autocad.Engine.Version; }
        catch (EngineFailure e) { Assert.Skip(e.Message); }
    }

    public Task<JsonObject> Run(string drawing, string? saved, params Step[] steps) => Run(new Order(drawing, steps, saved));

    public async Task<JsonObject> Run(Order order)
    {
        NeedsAutocad();
        try
        {
            var answer = await Services.Engine.Run(order, TestContext.Current.CancellationToken);
            Assert.DoesNotContain(Answer.Restarted, answer.Body[Answer.Warnings]?.ToJsonString() ?? "");
            return answer.Body;
        }
        catch (EngineFailure e) when (e.Log is { } log) { throw new EngineFailure(e.Code, $"{e.Message}: {log}"); }
    }

    public Task<JsonObject> Did(string drawing, string? saved, params Step[] steps) => Did(new Order(drawing, steps, saved));

    public async Task<JsonObject> Did(Order order)
    {
        var body = await Run(order);
        Assert.True((string?)body["status"] == "ok", body.ToJsonString());
        return body;
    }

    public async Task<JsonObject[]> Entities(string drawing) =>
        [.. (await Did(drawing, null, Make("inspect.database.graph")))["steps"]![0]!["result"]!["entities"]!.AsArray().Select(e => e!.AsObject())];

    internal async Task<Dictionary<string, (string Code, string Value)[]>> Records(string drawing)
    {
        var file = Path.ChangeExtension(New("기록"), ".dxf");
        await Did(drawing, null, new Step("transform.database.dxf_out", new JsonObject { ["out"] = file }));
        return Dxf.Records(file);
    }

    public string Sample(params string[] parts)
    {
        try
        {
            var drawing = Path.Combine([Services.Home.Autocad.At.Folder, "Sample", .. parts]);
            Assert.SkipUnless(File.Exists(drawing), $"this AutoCAD has no {drawing}");
            return drawing;
        }
        catch (EngineFailure e) { Assert.Skip(e.Message); throw; }
    }

    public string New(string name) => Path.Combine(Folder, $"{Guid.NewGuid():N} {name}.dwg");

    public static Step Make(string operation, string args = "{}") => new(operation, JsonNode.Parse(args)!.AsObject());

    public static Step Line(int x) => Make("write.entity.line", $$"""{"start":[{{x}},0,0],"end":[{{x}},5,0],"layer":"A"}""");
}

[Trait("needs", "autocad")]
public sealed class EngineTests(LiveEngine live) : IClassFixture<LiveEngine>
{
    static Step Make(string operation, string args = "{}") => LiveEngine.Make(operation, args);

    static Step Xdata(string values) => Make("modify.entity.xdata", $$"""{"handle":{"$step":0},"app_name":"앱","values":{{values}}}""");

    [Fact]
    public async Task The_registry_says_what_the_engine_says()
    {
        await live.Did(live.Blank, null, Make("inspect.engine.operations"));
        var envelope = await Server.Envelope("cad.registry_sync", new() { ["check"] = true }, live.Services, TestContext.Current.CancellationToken);
        Assert.True((string?)envelope["result"]?["status"] == "ok", envelope.ToJsonString());
    }

    [Fact]
    public async Task A_step_can_use_what_an_earlier_step_made()
    {
        var body = await live.Did(live.Blank, null, LiveEngine.Line(3), Make("inspect.entity.properties", """{"handle":{"$step":0}}"""));
        Assert.Equal("AcDbLine", (string?)body["steps"]![1]!["result"]!["class"]);
    }

    [Fact]
    public async Task An_attribute_that_was_erased_is_no_part_of_its_insert_any_more()
    {
        var made = live.New("속성");
        await live.Did(live.Blank, made, Make("write.block.simple_create", """{"name":"B","seed_line":1}"""), Make("write.entity.attribdef", """{"position":[1,1,0],"tag":"NO","text":"d","height":2,"block":"B"}"""),
            Make("write.entity.blockref", """{"name":"B","position":[10,20,0],"attributes":[{"tag":"NO","value":"7"}]}"""));
        var attribute = (string)Assert.Single(Assert.Single(await live.Entities(made))["attributes"]!.AsArray())!["handle"]!;
        var read = await live.Did(made, null, Make("modify.entity.erase", $$"""{"handle":"{{attribute}}"}"""), Make("inspect.database.graph"));
        Assert.Empty(Assert.Single(read["steps"]![1]!["result"]!["entities"]!.AsArray())!["attributes"]!.AsArray());
    }

    [Theory]
    [InlineData("41 1", new double[] { 10, 20, 0, 211, 70, 0 })]
    [InlineData("41 2 42 3 50 30", new double[] { -15, 20, 0, 184.937, 164.301, 0 })]
    [InlineData("41 2 42 3 50 30 210 0 220 0 230 -1", new double[] { -184.937, 20, 0, 15, 164.301, 0 })]
    [InlineData("50 30 210 0.6 220 0 230 0.8", new double[] { -131.041, -15, 12, -16, 184.071, 98.281 })]
    public async Task The_box_of_a_grid_of_inserts_is_the_one_autocad_zooms_to(string turned, double[] box)
    {
        var drawing = Dxf($"0 INSERT 8 0 2 S 10 10 20 20 30 0 {turned} 70 3 71 2 44 100 45 50");
        var graph = (await live.Did(drawing, null, Make("inspect.database.graph")))["steps"]![0]!["result"]!;
        Assert.Equal(box, graph["entities"]![0]!["bbox"]!.AsArray().Select(n => Math.Round((double)n!, 3)));
        Assert.Equal(box, new[] { "extmin", "extmax" }.SelectMany(end => graph["database"]!["extents"]![end]!.AsArray()).Select(n => Math.Round((double)n!, 3)));
    }

    [Theory]
    [InlineData("write.entity.arc", """{"center":[1000,1000,0],"radius":100,"start_angle":0.3,"end_angle":2.0}""")]
    [InlineData("write.entity.arc", """{"center":[-3000,500,0],"radius":7,"start_angle":3.0,"end_angle":5.5}""")]
    [InlineData("write.entity.ellipse", """{"center":[40,90,0],"major_axis":[30,20,0],"radius_ratio":0.4}""")]
    public async Task A_spline_has_the_box_of_the_curve_it_repeats(string operation, string args)
    {
        var body = await live.Did(live.Blank, null, Make(operation, args), Make("modify.curve.to_spline", """{"handle":{"$step":0}}"""),
            Make("inspect.entity.geomextents", """{"handle":{"$step":0}}"""), Make("inspect.entity.geomextents", """{"handle":{"$step":1}}"""), Make("inspect.database.graph"));
        var steps = body["steps"]!.AsArray().Select(s => s!["result"]!).ToArray();
        double[][] boxes = [.. steps[2..4].Select(b => (double[])[.. Numbers(b["min"]!), .. Numbers(b["max"]!)]), .. steps[4]["entities"]!.AsArray().Select(e => Numbers(e!["bbox"]!))];
        Assert.Equal(4, boxes.Length);
        Assert.All(boxes, box => Assert.All(boxes[0].Zip(box), side => Assert.Equal(side.First, side.Second, 1e-4)));

        static double[] Numbers(JsonNode list) => [.. list.AsArray().Select(n => (double)n!)];
    }

    [Fact]
    public async Task A_missing_xref_is_shown_whole_and_an_image_without_a_file_is_not_shown()
    {
        var body = await live.Did(Repository.At("tests", "fixtures", "unseen_parts.dwg"), null, Make("inspect.database.graph"));
        var extents = body["steps"]![0]!["result"]!["database"]!["extents"]!;
        Assert.Equal((-100.06, 10, 5), (Math.Round((double)extents["extmin"]![1]!, 2), (double)extents["extmax"]![0]!, (double)extents["extmax"]![1]!));
    }

    [Theory]
    [InlineData("", 5)]
    [InlineData("\\P ", 5)]
    [InlineData("가", 500)]
    public async Task Text_that_shows_nothing_does_not_widen_the_drawing(string text, double top)
    {
        var note = new Step("write.entity.mtext", new JsonObject { ["position"] = new JsonArray(500, 500, 0), ["text"] = text });
        var body = await live.Did(live.Blank, null, LiveEngine.Line(3), note, Make("inspect.database.graph"));
        Assert.Equal(top, (double)body["steps"]![2]!["result"]!["database"]!["extents"]!["extmax"]![1]!);
    }

    [Theory]
    [InlineData("""{"operation":"write.layer.create","name":"벽","args":{"color_index":3}}""", "벽", 3, "")]
    [InlineData("""{"operation":"write.layer.create","name":"벽","color_index":3,"save":true,"source_agent":"x"}""", "벽", 3, "save source_agent")]
    [InlineData("""{"operation":"write.layer.create","name":"문","args":{"name":"벽","color_index":3},"nmae":"창"}""", "벽", 3, "nmae")]
    public async Task A_job_may_hold_arguments_beside_args_and_names_what_it_ignores(string job, string name, int color, string ignored)
    {
        var body = await live.Did(live.Blank, null, Make("write.layer.create", job), Make("inspect.layers"));
        Assert.Equal(ignored, string.Join(' ', body["steps"]![0]!["ignored"]?.AsArray().Select(n => (string)n!) ?? []));
        Assert.Contains(body["steps"]![1]!["result"]!["records"]!.AsArray(), l => ((string)l!["name"]!, (int)l["color"]!) == (name, color));
    }

    [Fact]
    public async Task A_wrong_name_inside_args_is_refused_in_a_job_as_well()
    {
        var body = await live.Run(live.Blank, null, Make("write.layer.create", """{"operation":"write.layer.create","args":{"nmae":"벽"}}"""));
        Assert.Equal("INVALID_ARGUMENT", (string?)body["steps"]![0]!["error_code"]);
    }

    [Fact]
    public async Task Text_seen_from_behind_says_so()
    {
        var drawing = Dxf("0 TEXT 8 0 10 0 20 0 30 0 40 2 1 AB 50 30 0 TEXT 8 0 10 0 20 0 30 0 40 2 1 AB 50 30 210 0 220 0 230 -1");
        Assert.Equal(["[0,0,1]", "[0,0,-1]"], (await live.Entities(drawing)).Select(e => e["normal"]!.ToJsonString()));
    }

    [Fact]
    public async Task A_text_with_a_big_font_for_its_normal_font_is_measured_in_simplex_whatever_came_before_it()
    {
        string[] fonts = ["simplex.shx", "whgtxt.shx", "txt.shx", "whgtxt.shx", "arial.ttf", "whgtxt.shx"];
        var styles = string.Concat(fonts.Select((font, i) => $"0 STYLE 2 S{i} 70 0 40 0 41 1 50 0 71 0 42 2.5 3 {font} "));
        var texts = string.Join(' ', fonts.Select((_, i) => $"0 TEXT 8 0 10 0 20 0 30 0 40 2 1 AB(#) 7 S{i}"));
        var boxes = (await live.Entities(Dxf(texts, $"0 TABLE 2 STYLE 70 {fonts.Length} {styles}0 ENDTAB"))).Select(e => e["bbox"]!.ToJsonString()).ToArray();
        Assert.Equal([boxes[0], boxes[0], boxes[2], boxes[0], boxes[4], boxes[0]], boxes);
        Assert.Equal(3, boxes.Distinct().Count());
    }

    [Fact]
    public async Task Measuring_takes_no_handle_of_the_drawing()
    {
        var point = Make("write.entity.point", """{"position":[0,0,0],"layer":"A"}""");
        var body = await live.Did(live.Blank, null, LiveEngine.Line(1), point, Make("inspect.database.graph"), LiveEngine.Line(2));
        var handles = body["steps"]!.AsArray().Select(s => (string?)s!["result"]!["handle"]).OfType<string>().Select(h => Convert.ToInt64(h, 16)).ToArray();
        Assert.Equal([handles[0], handles[0] + 1, handles[0] + 2], handles);
    }

    [Fact]
    public async Task The_frozen_layers_of_a_viewport_come_in_the_order_of_the_layers()
    {
        const int Layer = 1003;
        var graph = (await live.Did(live.Sample("Sheet Sets", "Architectural", "S-02.dwg"), null, Make("inspect.database.graph")))["steps"]![0]!["result"]!;
        var layers = graph["symbol_tables"]!["layers"]!.AsArray().Select((l, i) => ((string)l!["name"]!, i)).ToDictionary();
        var frozen = graph["entities"]!.AsArray().SelectMany(e => e!["xdata"]?.AsArray() ?? [])
            .Select(app => app!["rows"]!.AsArray().Where(r => (int)r!["code"]! == Layer).Select(r => layers[(string)r!["value"]!]).ToArray()).Where(list => list.Length > 1).ToArray();
        Assert.NotEmpty(frozen);
        Assert.All(frozen, list => Assert.Equal(list.Order(), list));
    }

    [Fact]
    public async Task A_drawing_stays_in_its_layout_when_its_references_are_loaded()
    {
        var saved = live.New("배치");
        var steps = (await live.Did(live.Sample("Sheet Sets", "Architectural", "S-02.dwg"), saved, Make("inspect.database.summary"), LiveEngine.Line(1), Make("transform.database.deep_clone", """{"handle":{"$step":1}}""")))["steps"]!;
        Assert.False((bool)steps[0]!["result"]!["tilemode"]!);
        var copy = (string?)steps[2]!["result"]!["clone_handle"];
        Assert.Equal("paper", (string?)(await live.Entities(saved)).Single(e => (string?)e["handle"] == copy)["space"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_walls_of_an_architectural_drawing_are_as_thick_as_in_an_open_drawing(bool attached)
    {
        var drawing = live.Sample("Sample Drawings", "Furniture Plan.dwg");
        if (attached) drawing = Attached(drawing);
        var boxes = await Boxes(drawing, "Aec");
        Assert.NotEmpty(boxes);
        Assert.Equal(await Boxes(drawing, "Aec", asDocument: true), boxes);
    }

    [Theory]
    [InlineData("Floor Plan.dwg", false)]
    [InlineData("Floor Plan.dwg", true)]
    [InlineData("Furniture Plan.dwg", false)]
    [InlineData("Stairs Roof Plan.dwg", false)]
    public async Task The_walls_doors_and_stairs_of_an_architectural_drawing_have_their_height(string name, bool asDocument)
    {
        var drawing = live.Sample("Sample Drawings", name);
        foreach (var kind in (string[])["AecDbWall", "AecDbDoor", "AecDbStair", "AecDbRailing", "AecDbWindowAssembly"])
        {
            var boxes = await Boxes(drawing, kind, asDocument);
            Assert.NotEmpty(boxes);
            Assert.All(boxes.Values, box => Assert.InRange(Height(box), FiveFeet, TwentyFeet));
        }
    }

    [Theory]
    [InlineData("AecDbWall")]
    [InlineData("AecDbDoor")]
    [InlineData("AecDbStair")]
    public async Task One_object_of_an_architectural_drawing_has_the_box_it_has_among_all(string kind)
    {
        var drawing = live.Sample("Sample Drawings", "Floor Plan.dwg");
        foreach (var (handle, box) in (await Boxes(drawing, kind)).Take(3))
        {
            var one = await Box(drawing, handle);
            Assert.InRange(Height(one), FiveFeet, TwentyFeet);
            Assert.Equal(box, one);
        }
    }

    [Fact]
    public async Task A_block_of_stairs_is_as_high_as_its_railings()
    {
        const string stairs = "1ECB";
        var drawing = live.Sample("Sample Drawings", "Furniture Plan.dwg");
        var among_all = (await live.Entities(drawing)).Single(e => (string?)e["handle"] == stairs)["bbox"]!.AsArray();
        var railings = (await Boxes(drawing, "AecDbRailing")).Values.Max(Height);
        Assert.InRange(railings, FiveFeet, TwentyFeet);
        Assert.Equal(railings, (double)among_all[5]! - (double)among_all[2]!, 5);
        Assert.Equal(railings, Height(await Box(drawing, stairs)), 5);
    }

    const double FiveFeet = 60, TwentyFeet = 240;

    static double Height(string box) => box.Split(' ').Select(double.Parse).ToArray() is var at ? at[5] - at[2] : 0;

    async Task<string> Box(string drawing, string handle)
    {
        var one = (await live.Did(drawing, null, Make("inspect.entity.geomextents", new JsonObject { ["handle"] = handle }.ToJsonString())))["steps"]![0]!["result"]!;
        return string.Join(' ', one["min"]!.AsArray().Concat(one["max"]!.AsArray()).Select(x => Math.Round((double)x!, 6) + 0));
    }

    [Fact]
    public async Task An_architectural_drawing_whose_blocks_hold_each_other_is_read()
    {
        var saved = live.New("고리");
        var insert = Make("transform.database.insert_block", new JsonObject { ["name"] = "ring", ["path"] = Repository.At("tests", "fixtures", "membership_cycle.dwg") }.ToJsonString());
        await live.Did(live.Sample("Sample Drawings", "Furniture Plan.dwg"), saved, insert, Make("write.block.insert", """{"name":"ring","position":[0,0,0]}"""));
        await live.Did(new Order(saved, [Make("inspect.database.summary")]) { Limit = TimeSpan.FromMinutes(1) });
    }

    [Theory]
    [InlineData("AecDbWall", true, "write.layer.create", """{"name":"NEW"}""")]
    [InlineData("AecDbMassElem", true, "write.layer.create", """{"name":"NEW"}""")]
    [InlineData("AecsDbMember", true, "write.layer.create", """{"name":"NEW"}""")]
    [InlineData("AecsDbMember", true, "inspect.layers", "{}")]
    [InlineData("AecsDbMember", false, "transform.database.save_as", """{"out":"$"}""")]
    public async Task Saving_leaves_the_boxes_of_an_architectural_drawing_alone(string kind, bool by_the_order, string operation, string args)
    {
        var (drawing, saved) = (live.Sample("Sample Drawings", "Furniture Plan.dwg"), live.New("건축"));
        var step = Make(operation, args.Replace("$", saved.Replace('\\', '/')));
        await (by_the_order ? live.Did(drawing, saved, step, Make("inspect.database.summary")) : live.Did(drawing, null, step));
        var boxes = await Boxes(saved, kind);
        Assert.NotEmpty(boxes);
        Assert.Equal(await Boxes(drawing, kind), boxes);
    }

    [Fact]
    public async Task Saving_leaves_the_boxes_of_an_architectural_drawing_alone_when_another_is_attached()
    {
        var folder = Scratch.New("attached");
        var (host, part, saved) = (Path.Combine(folder, "host.dwg"), Path.Combine(folder, "part.dwg"), Path.Combine(folder, "saved.dwg"));
        foreach (var copy in (string[])[host, part]) FileCopy.ByReading(live.Sample("Sample Drawings", "Furniture Plan.dwg"), copy);
        await live.Services.Engine.Play(new Script(host, ["_.-XREF", "_A", $"\"{part}\"", "0,0,0", "1", "1", "0", "_.QSAVE", "QUIT"]) { Writes = true }, TestContext.Current.CancellationToken);
        await live.Did(host, saved, Make("inspect.database.graph"), Make("write.layer.create", """{"name":"NEW"}"""));
        var boxes = await Boxes(saved, "AecsDbMember");
        Assert.Contains(boxes.Values, of_both => of_both.Contains('|'));
        Assert.Equal(await Boxes(host, "AecsDbMember"), boxes);
    }

    static string Attached(string part)
    {
        var folder = Scratch.New("attached");
        FileCopy.ByReading(part, Path.Combine(folder, "membership_part.dwg"));
        var host = Path.Combine(folder, "host.dwg");
        FileCopy.ByReading(Repository.At("tests", "fixtures", "membership_xref.dwg"), host);
        return host;
    }

    async Task<Dictionary<string, string>> Boxes(string drawing, string kind, bool asDocument = false)
    {
        var graph = (await live.Run(new Order(drawing, [Make("inspect.database.graph")]) { AsDocument = asDocument }))["steps"]![0]!["result"]!;
        return graph["block_definitions"]!.AsArray().SelectMany(b => b!["def_entities"]!.AsArray()).Concat(graph["entities"]!.AsArray()).Where(e => ((string)e!["dxf_name"]!).StartsWith(kind, StringComparison.Ordinal))
            .GroupBy(e => (string)e!["handle"]!, e => string.Join(' ', e!["bbox"]!.AsArray().Select(x => Math.Round((double)x!, 6) + 0)))
            .ToDictionary(same => same.Key, same => string.Join('|', same.Order()));
    }

    [Fact]
    public async Task A_text_has_the_same_angle_whatever_the_coordinate_system_of_the_open_drawing()
    {
        var drawing = live.Sample("Mechanical Sample", "Mechanical - Xref.dwg");
        async Task<(string?, double)[]> Angles(bool as_document) =>
            [.. (await live.Run(new Order(drawing, [Make("inspect.database.graph")]) { AsDocument = as_document }))["steps"]![0]!["result"]!["entities"]!.AsArray()
                .Where(e => (string?)e!["dxf_name"] == "AcDbMText").Select(e => ((string?)e!["handle"], Math.Round((double)e["rotation"]!, 9)))];
        var angles = await Angles(false);
        Assert.Contains(angles, a => a.Item2 != 0);
        Assert.Equal(angles, await Angles(true));
    }

    [Fact]
    public async Task A_dimension_that_was_never_drawn_tells_what_it_measures()
    {
        var graph = (await live.Did(live.Sample("ko-KR", "Dynamic Blocks", "Structural - Metric.dwg"), null, Make("inspect.database.graph")))["steps"]![0]!["result"]!;
        var dimensions = graph["block_definitions"]!.AsArray().SelectMany(b => b!["def_entities"]!.AsArray()).Where(e => ((string)e!["dxf_name"]!).EndsWith("Dimension", StringComparison.Ordinal)).ToArray();
        Assert.All(dimensions, d => Assert.Null(d!["dim_block_handle"]));
        Assert.Equal([16.8333, 1.7359, 16.8333, 1.7359], dimensions.Select(d => Math.Round((double)d!["measurement"]!, 4)));
    }

    string Dxf(string entities, string tables = "")
    {
        var path = Path.ChangeExtension(live.New("글"), ".dxf");
        var block = "0 BLOCK 8 0 2 S 70 0 10 0 20 0 30 0 0 LINE 8 0 10 0 20 0 30 0 11 1 21 0 31 0 0 ENDBLK 8 0";
        File.WriteAllText(path, $"0 SECTION 2 TABLES {tables} 0 ENDSEC 0 SECTION 2 BLOCKS {block} 0 ENDSEC 0 SECTION 2 ENTITIES {entities} 0 ENDSEC 0 EOF".Replace("  ", " ").Replace(' ', '\n'));
        return path;
    }

    [Fact]
    public async Task An_erased_entity_is_not_in_the_saved_drawing()
    {
        var saved = live.New("지운 선");
        await live.Did(live.Blank, saved, LiveEngine.Line(1), LiveEngine.Line(2), Make("modify.entity.erase", """{"handle":{"$step":0}}"""));
        Assert.Single(await live.Entities(saved));
    }

    [Fact]
    public async Task An_empty_list_removes_the_xdata()
    {
        var (with, without) = (live.New("있음"), live.New("없음"));
        await live.Did(live.Blank, with, LiveEngine.Line(1), Xdata("""[{"code":1000,"value":"가"}]"""));
        Assert.NotNull(Assert.Single(await live.Entities(with))["xdata"]);
        await live.Did(live.Blank, without, LiveEngine.Line(1), Xdata("""[{"code":1000,"value":"가"}]"""), Xdata("[]"));
        Assert.Null(Assert.Single(await live.Entities(without))["xdata"]);
    }

    [Theory]
    [InlineData("modify.entity.erase", "")]
    [InlineData("modify.entity.transform", ""","translate":[0,1,0]""")]
    [InlineData("modify.entity.xdata", ""","app_name":"앱","values":[{"code":1000,"value":"가"}]""")]
    [InlineData("write.entity.set_xdata", ""","app":"앱","value":"가" """)]
    [InlineData("automate.property.set", ""","property":"Thickness","value":"2" """)]
    [InlineData("define.constraint.geometric", "")]
    public async Task What_lies_on_a_locked_layer_is_read_and_not_changed(string operation, string more)
    {
        Step On(string name, string rest = "") => Make(name, $$"""{"handle":{"$step":0}{{rest}}}""");
        var body = await live.Run(live.Blank, null, LiveEngine.Line(1), Make("write.layer.create", """{"name":"A","locked":true}"""), On("inspect.entity.properties"), On(operation, more));
        Assert.Equal(("ok", "ok", "OnLockedLayer"), ((string?)body["steps"]![1]!["status"], (string?)body["steps"]![2]!["status"], (string?)body["steps"]![3]!["error_code"]));
        Assert.Contains("'A'", (string?)body["steps"]![3]!["error"]);
    }

    [Theory]
    [InlineData("hatch_style", "2.0", null)]
    [InlineData("hatch_style", "9", "entity: 9 is none of 0 (Normal), 1 (Outer), 2 (Ignore)")]
    [InlineData("pattern_type", "1.5", "entity: whole number expected")]
    public async Task A_choice_is_a_whole_number_that_stands_for_something(string name, string value, string? error)
    {
        var hatch = $$"""{"kind":"hatch","pattern_name":"ANSI31","{{name}}":{{value}},"loops":[{"loop_type":3.0,"vertices":[{"point":[0,0]},{"point":[9,0]},{"point":[9,9]}]}]}""";
        Assert.Equal(error, (string?)(await live.Run(live.Blank, null, Make("write.block.append_entity", $$"""{"entity":{{hatch}}}""")))["steps"]![0]!["error"]);
    }

    [Theory]
    [InlineData("write.layer.create", """{"name":"벽","linetype":"NOLT"}""", "linetype 'NOLT' not found and could not be loaded from acad.lin")]
    [InlineData("write.dimstyle.create", """{"name":"치수","dimltype":"NOLT"}""", "dimltype 'NOLT' not found and could not be loaded from acad.lin")]
    public async Task What_the_drawing_does_not_have_is_told_as_a_warning(string operation, string args, string warning)
    {
        var step = Make(operation, args);
        var said = (await live.Did(live.Blank, null, step, step with { Answer = Path.ChangeExtension(live.New("답"), ".json") }))["steps"]!.AsArray();
        Assert.All(said, one => Assert.Equal([warning], one!["warnings"]?.AsArray().Select(w => (string)w!) ?? []));
    }

    [Theory]
    [InlineData("write.entity.spline", """{"points":[[0,0,0],[1e16,0,0],[5,5,0],[9,9,0]]}""", "points: 10000000000000000 is out of range; a number must be from -1e15 to 1e15")]
    [InlineData("write.entity.line", """{"start":[0,0,0],"end":[-1e400,0,0]}""", "end: -Infinity is out of range; a number must be from -1e15 to 1e15")]
    [InlineData("write.ucs.create", """{"name":"U","x_axis":[1,0,0],"y_axis":[2,0,0]}""", "x_axis and y_axis must be two directions that are not parallel")]
    [InlineData("write.view.create", """{"name":"V","height":-5}""", "height must be greater than 0")]
    [InlineData("write.linetype.create", """{"name":"L","dash_lengths":[0,0]}""", "one of dash_lengths must differ from 0")]
    public async Task What_AutoCAD_could_not_open_or_draw_again_is_refused(string operation, string args, string error)
    {
        var step = (await live.Run(live.Blank, null, Make(operation, args)))["steps"]![0]!;
        Assert.Equal(("INVALID_ARGUMENT", error), ((string?)step["error_code"], (string?)step["error"]));
    }

    [Fact]
    public async Task A_drawing_is_saved_though_AutoCAD_names_a_nameless_block_anew()
    {
        var saved = live.New("이름없는블록");
        await live.Did(live.Sample("ko-KR", "Dynamic Blocks", "Structural - Metric.dwg"), saved, LiveEngine.Line(1));
        Assert.True(File.Exists(saved));
    }

    [Theory]
    [InlineData(1005, "\"벽\"", "a handle in hexadecimal expected")]
    [InlineData(1005, "\"0x1F\"", "a handle in hexadecimal expected")]
    [InlineData(1005, "\"\"", "a handle in hexadecimal expected")]
    [InlineData(1040, "\"벽\"", "number expected")]
    [InlineData(1040, "1e400", "this number is out of range")]
    public async Task Xdata_takes_only_what_belongs_to_its_code(int code, string value, string error)
    {
        var step = (await live.Run(live.Blank, null, LiveEngine.Line(1), Xdata($$"""[{"code":{{code}},"value":{{value}}}]""")))["steps"]![1]!;
        Assert.Equal(("MALFORMED_XDATA_CODE", $"values[0] code {code}: {error}"), ((string?)step["error_code"], (string?)step["error"]));
    }

    [Theory]
    [InlineData("Thickness", "2", "2.000000", null)]
    [InlineData("Thickness", "0", "0.000000", null)]
    [InlineData("Thickness", "nan", "0.000000", "InvalidInput")]
    [InlineData("Thickness", "1e999", "0.000000", "InvalidInput")]
    [InlineData("CastShadows", "true", "0", "PROPERTY_NOT_KEPT")]
    [InlineData("HasSaveVersionOverride", "true", "0", "PROPERTY_NOT_KEPT")]
    [InlineData("LineWeight", "30", "30", null)]
    [InlineData("LineWeight", "LnWtByBlock", "-2", null)]
    [InlineData("LineWeight", "31", "-1", "InvalidInput")]
    [InlineData("Color", "255,0,0", "255,0,0", null)]
    [InlineData("Color", "BYBLOCK", "BYBLOCK", null)]
    [InlineData("Color", "256", "BYLAYER", "InvalidInput")]
    [InlineData("LayerId", "10", "10", null)]
    [InlineData("LinetypeId", "FFFF", "15", "InvalidInput")]
    [InlineData("LinetypeId", "10", "15", "InvalidInput")]
    [InlineData("Normal", "0,0,-1", "0.000000 0.000000 -1.000000", null)]
    public async Task A_property_is_set_only_when_the_drawing_keeps_it(string property, string value, string shown, string? error)
    {
        var saved = live.New("속성");
        var steps = (await live.Run(live.Blank, saved, LiveEngine.Line(1), Make("automate.property.set", $$"""{"handle":{"$step":0},"property":"{{property}}","value":"{{value}}"}""")))["steps"]!;
        Assert.Equal(error, (string?)steps[1]!["error_code"]);
        if (error is not null) await live.Did(live.Blank, saved, LiveEngine.Line(1));
        var line = Assert.Single(await live.Entities(saved));
        var properties = (await live.Did(saved, null, Make("inspect.entity.properties", $$"""{"handle":"{{line["handle"]}}"}""")))["steps"]![0]!["result"]!["properties"]!.AsArray();
        Assert.Equal(shown, (string?)properties.Single(p => (string?)p!["name"] == property)!["value_string"]);
    }

    [Fact]
    public async Task A_value_that_is_no_choice_of_the_property_gets_the_choices_back()
    {
        var body = await live.Run(live.Blank, null, Make("write.entity.text", """{"position":[0,0,0],"text":"가"}"""), Make("automate.property.set", """{"handle":{"$step":0},"property":"HorizontalMode","value":"9"}"""));
        Assert.Equal("value '9' is none of 0 (TextLeft), 1 (TextCenter), 2 (TextRight), 3 (TextAlign), 4 (TextMid), 5 (TextFit)", (string?)body["steps"]![1]!["error"]);
    }

    [Theory]
    [InlineData("[[0,0,0],[10,0,0]]", null)]
    [InlineData("[[0,0,0],[20,0,0]]", "INVALID_ARGUMENT")]
    public async Task Two_names_of_one_argument_must_hold_one_value(string vertices, string? error)
    {
        var body = await live.Run(live.Blank, null, Make("write.entity.mline", $$"""{"points":[[0,0,0],[10,0,0]],"vertices":{{vertices}}}"""));
        Assert.Equal(error, (string?)body["steps"]![0]!["error_code"]);
    }

    [Fact]
    public async Task No_name_of_the_original_lets_an_operation_write_over_it()
    {
        var original = live.New("원본");
        await live.Did(live.Blank, original, LiveEngine.Line(1));
        var bytes = File.ReadAllBytes(original);
        foreach (var name in (string[])[original, @"\\?\" + original])
            Assert.Equal("error", (string?)(await live.Run(original, null, Make("transform.database.wblock", new JsonObject { ["out"] = name, ["overwrite"] = true }.ToJsonString())))["status"]);
        Assert.Equal(bytes, File.ReadAllBytes(original));
    }

    [Fact]
    public async Task A_step_that_fails_saves_nothing()
    {
        var saved = live.New("실패");
        var body = await live.Run(live.Blank, saved, LiveEngine.Line(1), Make("modify.entity.erase", """{"handle":"FFFF"}"""));
        Assert.Equal("error", (string?)body["status"]);
        Assert.False(File.Exists(saved));
    }

    [Fact]
    public async Task Nothing_a_failed_step_began_is_left_in_the_drawing()
    {
        var saved = live.New("되돌림");
        Step names = Make("inspect.dictionary.named_objects", "{}"), radius = Make("define.constraint.dimensional.radiusDiameter", """{"handle":{"$step":0}}""");
        var steps = (await live.Run(new Order(live.Blank, [LiveEngine.Line(1), radius, names, LiveEngine.Line(2)], saved) { CarryOn = true }))["steps"]!;
        Assert.Equal("DIMENSIONAL_CONSTRAINT_FAILED", (string?)steps[1]!["error_code"]);
        Assert.DoesNotContain("ASSOCNETWORK", steps[2]!.ToJsonString());
        Assert.DoesNotContain("ASSOCNETWORK", (await live.Did(saved, null, names)).ToJsonString());
        Assert.Equal(2, (await live.Entities(saved)).Length);
    }
}
