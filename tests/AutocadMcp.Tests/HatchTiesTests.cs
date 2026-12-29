using System.Globalization;
using System.Text.Json.Nodes;
using AutocadMcp.Host;
using AutocadMcp.Ir;

namespace AutocadMcp.Tests;

[Trait("needs", "autocad")]
public abstract class HatchDrawing(LiveEngine live, bool asDocument) : IClassFixture<LiveEngine>
{
    protected LiveEngine Live => live;

    protected static readonly string Seed = Repository.At("tests", "fixtures", "hatches_seed.dwg");

    protected static Step Move(string handle, double x, double y) => LiveEngine.Make("modify.entity.transform", string.Create(CultureInfo.InvariantCulture, $$"""{"handle":"{{handle}}","translate":[{{x}},{{y}},0]}"""));
    protected static Step Add(string entity) => LiveEngine.Make("write.block.append_entity", $$"""{"entity":{{entity}}}""");
    protected static Step Move(int made, double x, double y) => new("modify.entity.transform", new JsonObject { ["handle"] = Made(made), ["translate"] = new JsonArray(x, y, 0) });
    protected static Step Erase(string handle) => LiveEngine.Make("modify.entity.erase", $$"""{"handle":"{{handle}}"}""");
    protected static Step Erase(int made) => new("modify.entity.erase", new JsonObject { ["handle"] = Made(made) });
    protected static JsonNode Made(int step) => new JsonObject { ["$step"] = step, ["at"] = "new_handle" };
    protected static Step Tie(string hatch, params string[][] sources) => Tie(hatch, [.. sources.Select(s => s.Select(h => (JsonNode)h).ToArray())]);
    protected static Step Tie(JsonNode hatch, params JsonNode[][] sources) => new("write.block.relink_hatch_assoc", new JsonObject
    {
        ["hatch_handle"] = hatch,
        ["loops_source_handles"] = new JsonArray([.. sources.Select(s => new JsonArray(s))])
    });
    protected static Step Chain(string points, bool closed = false) => Add($$"""{"kind":"lwpolyline","closed":{{(closed ? 1 : 0)}},"points":[{{string.Join(',', points.Split(' ').Select(p => $"[{p}]"))}}]}""");
    protected static Step Fill(params string[] loops) => Fill(7, loops);
    protected static Step Fill(int type, params string[] loops) => Add($$"""{"kind":"hatch","pattern_name":"SOLID","is_solid_fill":true,"loops":[{{string.Join(',', loops.Select(l => $$"""{"loop_type":{{type}},"vertices":[{{string.Join(',', l.Split(' ').Select(p => $$"""{"point":[{{p}}]}"""))}}]}"""))}}]}""");

    protected static string Boundary(JsonNode hatch) => string.Join(" | ", hatch["loops"]!.AsArray().Select(l => $"{l!["loop_type"]}: {string.Join(' ', (l["vertices"] ?? l["edges"])!.AsArray().Select(v => v!["point"]?.ToJsonString() ?? (string)v["type"]!))}"));

    protected static string[] Sources(JsonNode hatch) => [.. (hatch["assoc_source_handles"] as JsonArray ?? []).SelectMany(l => l!.AsArray()).Select(h => (string)h!).Order()];

    protected static (double X, double Y)[] Corners(JsonNode hatch, double x = 0) => [.. hatch["loops"]!.AsArray().SelectMany(l => Points(l!)).Select(p => (Math.Round(p.X + x, 6), Math.Round(p.Y, 6)))];

    protected static (double Left, double Right)[] Spans(JsonNode hatch, double size = 1) =>
        [.. hatch["loops"]!.AsArray().Select(l => Points(l!).Select(p => Math.Round(p.X / size, 6)).ToArray()).Select(x => (x.Min(), x.Max()))];

    static IEnumerable<(double X, double Y)> Points(JsonNode loop) =>
        (loop["vertices"] ?? loop["edges"])!.AsArray().SelectMany(v => new[] { "point", "start", "end", "center" }.Select(at => v![at])).OfType<JsonArray>().Select(p => ((double)p[0]!, (double)p[1]!));

    protected static string[] Lost(JsonObject body) => [.. (body["associations_lost"] as JsonArray ?? []).Select(h => (string)h!)];

    protected Task<JsonObject> Did(string drawing, string? saved, params Step[] steps) => live.Did(new Order(drawing, steps, saved) { AsDocument = asDocument });

    protected async Task<JsonObject> Hatch(string drawing, string? handle = null) =>
        (await live.Entities(drawing)).Single(e => (string)e["dxf_name"]! == "AcDbHatch" && (handle is null || (string)e["handle"]! == handle));
}

public abstract class HatchFollowing(LiveEngine live, bool asDocument) : HatchDrawing(live, asDocument)
{
    [Fact]
    public async Task A_hatch_follows_lines_that_cross()
    {
        var saved = Live.New("따라옴");
        Assert.Empty(Lost(await Did(Seed, saved, Move("2DB", -4, 0))));
        var hatch = await Hatch(saved, "2E4");
        Assert.Equal("7: [6,10,0] [0,10,0] [0,0,0] [6,0,0] [6,10,0]", Boundary(hatch));
        Assert.True((bool)hatch["is_associative"]!);
    }

    [Theory]
    [InlineData("2E4", "2DA 2DB 2DC 2DD 2E4", "")]
    [InlineData("2E4", "2E4 2DD 2DC 2DB 2DA", "2E7")]
    [InlineData("2EB", "2E7 2E8 2EB", "2DB")]
    [InlineData("30F", "304 305 306 307 308 30F", "2DB")]
    public async Task A_hatch_that_moves_with_its_whole_boundary_moves_once_and_stays_tied(string hatch, string moved, string alone)
    {
        var saved = Live.New("함께");
        var before = await Hatch(Seed, hatch);
        await Did(Seed, saved, [.. moved.Split(' ').Select(h => Move(h, 50, 0)), .. alone.Length > 0 ? new[] { Move(alone, .5, 0) } : []]);
        var after = await Hatch(saved, hatch);
        Assert.Equal(Corners(before, 50), Corners(after));
        Assert.Equal(Sources(before), Sources(after));
        Assert.True((bool)after["is_associative"]!);
    }

    [Fact]
    public async Task A_hatch_that_leaves_its_boundary_stays_where_it_was_put()
    {
        var saved = Live.New("혼자");
        Assert.Equal(["2E4"], Lost(await Did(Seed, saved, Move("2E4", 3, 3), Move("2DB", -4, 0))));
        var hatch = await Hatch(saved, "2E4");
        Assert.Equal([(3, 13)], Spans(hatch));
        Assert.False((bool)hatch["is_associative"]!);
    }

    [Theory]
    [InlineData(0, 5, 1, 0, 6)]
    [InlineData(5, 10, 1, 6, 10)]
    [InlineData(0, 5, -3, 0, 2)]
    [InlineData(5, 10, 3, 8, 10)]
    public async Task A_room_stays_on_its_side_of_a_wall_that_moves(double left, double right, double by, double newLeft, double newRight)
    {
        var saved = Live.New("벽");
        await Did(Live.Blank, saved, Chain("0,0 10,0 10,10 0,10", true), Chain("5,-1 5,11"), Fill($"{left},0 {right},0 {right},10 {left},10 {left},0"), Tie(Made(2), [Made(0), Made(1)]), Move(1, by, 0));
        var hatch = await Hatch(saved);
        Assert.Equal([(newLeft, newRight)], Spans(hatch));
        Assert.True((bool)hatch["is_associative"]!);
    }

    [Fact]
    public async Task A_hatch_between_lines_that_lay_on_each_other_does_not_slip_between_them()
    {
        var saved = Live.New("겹친선");
        await Did(Live.Blank, saved, Chain("20,10 0,10 0,0 20,0", true), Chain("22,0 0,0 0,10 22,10"), Fill("20,10 0,10 0,0 20,0 20,10"), Tie(Made(2), [Made(0), Made(1)]), Move(0, 0.2, 0.1));
        var hatch = await Hatch(saved);
        Assert.Equal([(0.2, 0.1), (0.2, 10), (20.2, 0.1), (20.2, 10)], Corners(hatch).Distinct().Order());
        Assert.True((bool)hatch["is_associative"]!);
    }

    [Theory]
    [InlineData(2, 2, 0, 7, 7, 10)]
    [InlineData(2, -2, 0, 3, 3, 10)]
    [InlineData(3, 2, 0, 5, 5, 10)]
    [InlineData(1, 2, 2, 5, 5, 10)]
    public async Task Rooms_whose_walls_lie_on_their_outline_stay_tied_to_all_of_them_order_after_order(int wall, double by, double left, double end, double start, double right)
    {
        var (drawing, moved, back) = (Live.New("겹친벽"), Live.New("옮긴벽"), Live.New("되돌린벽"));
        var made = (await Did(Live.Blank, drawing, Chain("0,0 10,0 10,10 0,10", true), Chain("0,-1 0,11"), Chain("5,-1 5,11"), Chain("10,-1 10,11"),
            Fill("0,0 5,0 5,10 0,10 0,0"), Fill("5,0 10,0 10,10 5,10 5,0"), Tie(Made(4), [Made(0), Made(1), Made(2)]), Tie(Made(5), [Made(0), Made(2), Made(3)])))["steps"]!.AsArray()
            .Take(6).Select(step => (string)step!["result"]!["new_handle"]!).ToArray();
        Assert.Empty(Lost(await Did(drawing, moved, Move(made[wall], by, 0))));
        await Are(moved, (left, end), (start, right));
        Assert.Empty(Lost(await Did(moved, back, Move(made[wall], -by, 0))));
        await Are(back, (0, 5), (5, 10));

        async Task Are(string where, params (double, double)[] spans)
        {
            var rooms = new[] { await Hatch(where, made[4]), await Hatch(where, made[5]) };
            Assert.Equal(spans, rooms.SelectMany(room => Spans(room)));
            Assert.Equal([$"{made[0]} {made[1]} {made[2]}", $"{made[0]} {made[2]} {made[3]}"], rooms.Select(room => string.Join(' ', Sources(room))));
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task A_hatch_keeps_its_shape_and_lets_go_when_all_its_lines_are_erased(int lines)
    {
        var saved = Live.New("테두리없음");
        Step[] drawn = lines == 1 ? [Chain("0,0 10,0 10,10 0,10", true)] : [Chain("0,10 0,0 10,0"), Chain("10,0 10,10 0,10")];
        var made = Enumerable.Range(0, lines).ToArray();
        var hatch = (string)(await Did(Live.Blank, saved, [.. drawn, Fill("0,0 10,0 10,10 0,10 0,0"), Tie(Made(lines), [.. made.Select(Made)]), .. made.Select(Erase)]))["steps"]![lines]!["result"]!["new_handle"]!;
        var kept = await Hatch(saved, hatch);
        Assert.Equal([(0, 10)], Spans(kept));
        Assert.False((bool)kept["is_associative"]!);
    }

    [Theory]
    [InlineData("0,-1 0,4", 3, true)]
    [InlineData("12,-1 12,11", 0, false)]
    public async Task A_line_that_bounds_nothing_lets_the_room_go_only_when_it_would_cut_it_in_two(string line, double by, bool stays)
    {
        var saved = Live.New("남는선");
        var lost = Lost(await Did(Live.Blank, saved, Chain("0,0 20,0 20,10 0,10", true), Chain("10,-1 10,11"), Chain(line), Fill("0,0 10,0 10,10 0,10 0,0"), Tie(Made(3), [Made(0), Made(1), Made(2)]), by > 0 ? Move(2, by, 0) : Move(1, 4, 0)));
        var hatch = await Hatch(saved);
        Assert.Equal(stays, lost.Length == 0);
        Assert.Equal([(0, 10)], Spans(hatch));
        Assert.Equal(stays, (bool)hatch["is_associative"]!);
    }
}

public sealed class HatchTiesInADocumentTests(LiveEngine live) : HatchFollowing(live, true);

public sealed class HatchTiesTests(LiveEngine live) : HatchFollowing(live, false)
{
    [Fact]
    public async Task A_hatch_whose_boundary_opens_keeps_its_shape_and_lets_go()
    {
        var saved = Live.New("열림");
        Assert.Equal(["2E4"], Lost(await Did(Seed, saved, Move("2DB", 40, 0))));
        var hatch = await Hatch(saved, "2E4");
        Assert.Equal("7: [10,10,0] [0,10,0] [0,0,0] [10,0,0] [10,10,0]", Boundary(hatch));
        Assert.False((bool)hatch["is_associative"]!);
    }

    [Fact]
    public async Task A_hatch_that_lets_go_keeps_its_data_and_its_group()
    {
        var (drawing, saved) = (Live.New("딸린것"), Live.New("놓음"));
        await Did(Seed, drawing, LiveEngine.Make("write.object.create_ext_dict", """{"handle":"2E4"}"""));
        var played = await Live.Services.Engine.Play(new Script(drawing,
        [
            "(dictadd (cdr (assoc 360 (entget (handent \"2E4\")))) \"K\" (entmakex '((0 . \"XRECORD\") (100 . \"AcDbXrecord\") (1 . \"V\"))))",
            "(command \"_.-GROUP\" \"_Create\" \"G\" \"\" (handent \"2E4\") (handent \"2DC\") \"\")", "_.QSAVE", "QUIT"
        ]) { Writes = true }, TestContext.Current.CancellationToken);
        Assert.True(played.ExitCode == 0, played.Output);
        Assert.Equal(["2E4"], Lost(await Did(drawing, saved, Move("2DB", 40, 0))));
        var (before, after) = (await Live.Records(drawing), await Live.Records(saved));
        var data = Assert.Single(before["2E4"].Within("ACAD_XDICTIONARY"));
        Assert.Contains(("3", "K"), before[data]);
        Assert.Equal("GROUP", before[Assert.Single(before["2E4"].Within("ACAD_REACTORS"))][0].Value);
        foreach (var kept in new[] { "ACAD_XDICTIONARY", "ACAD_REACTORS" }) Assert.Equal(before["2E4"].Within(kept), after["2E4"].Within(kept));
        Assert.Equal(before[data], after[data]);
    }

    [Theory]
    [InlineData(5, 100)]
    [InlineData(20, 0)]
    public async Task A_new_gap_is_closed_only_when_it_is_under_a_pixel_of_a_screen_that_shows_the_whole_hatch(double gap, double left)
    {
        var saved = Live.New("틈");
        var body = await Did(Live.Blank, saved, Chain("0,0 3000,0"), Chain("3000,0 3000,300"), Chain("3000,300 0,300"), Chain("0,300 0,0"),
            Fill("0,0 3000,0 3000,300 0,300 0,0"), Tie(Made(4), [Made(0), Made(1), Made(2), Made(3)]), Move(3, 100, gap));
        var hatch = await Hatch(saved);
        Assert.Equal([(left, 3000)], Spans(hatch));
        Assert.Equal((left > 0, left > 0 ? 0 : 1), ((bool)hatch["is_associative"]!, Lost(body).Length));
    }

    [Theory]
    [InlineData(50000, 5, 0)]
    [InlineData(50000, 50, 1)]
    [InlineData(50000, 80, 1)]
    [InlineData(50000, 300, 2)]
    [InlineData(20000, 20, 0)]
    [InlineData(20000, 80, 2)]
    public async Task A_wall_that_moves_off_its_corner_does_not_open_its_rooms_to_each_other(int view, double gap, int lost)
    {
        var (drawing, saved) = (Live.New("세 방"), Live.New("벽이 움직임"));
        await Did(Live.Blank, drawing, Chain("0,0 20000,0 20000,10000 0,10000", true), Add("""{"kind":"line","start":[8000,0,0],"end":[8000,10000,0]}"""), Add("""{"kind":"line","start":[8000,6000,0],"end":[20000,6000,0]}"""),
            Fill("0,0 8000,0 8000,10000 0,10000 0,0"), Fill("8000,0 20000,0 20000,6000 8000,6000 8000,0"), Fill("8000,6000 20000,6000 20000,10000 8000,10000 8000,6000"),
            Tie(Made(3), [Made(0), Made(1)]), Tie(Made(4), [Made(0), Made(1), Made(2)]), Tie(Made(5), [Made(0), Made(1), Made(2)]));
        var played = await Live.Services.Engine.Play(new Script(drawing, [$"(command \"_.ZOOM\" \"_C\" \"10000,5000\" \"{view}\")", "_.QSAVE", "QUIT"]) { Writes = true }, TestContext.Current.CancellationToken);
        Assert.True(played.ExitCode == 0, played.Output);
        var before = await Live.Entities(drawing);
        var told = Lost(await Did(drawing, saved, Move((string)before.First(e => (string)e["dxf_name"]! == "AcDbLine")["handle"]!, 0, gap)));
        var rooms = Rooms(await Live.Entities(saved));
        Assert.Equal(Rooms(before).Select(Shape), rooms.Select(Shape));
        Assert.Equal(rooms.Where(room => !(bool)room["is_associative"]!).Select(room => (string)room["handle"]!), told);
        Assert.Equal(lost, told.Length);

        static JsonObject[] Rooms(IEnumerable<JsonObject> entities) => [.. entities.Where(e => (string)e["dxf_name"]! == "AcDbHatch")];
        static string Shape(JsonObject room) => string.Join(' ', Corners(room).Distinct().Order());
    }

    [Fact]
    public async Task A_hatch_tied_to_lines_and_an_arc_keeps_the_kind_of_its_boundary()
    {
        var drawing = Live.New("선과호");
        await Did(Live.Blank, drawing,
            Add("""{"kind":"line","start":[0,0,0],"end":[10,0,0]}"""),
            Add("""{"kind":"arc","center":[10,5,0],"radius":5,"start_angle":-1.5707963267948966,"end_angle":1.5707963267948966}"""),
            Add("""{"kind":"line","start":[10,10,0],"end":[0,10,0]}"""),
            Add("""{"kind":"line","start":[0,10,0],"end":[0,0,0]}"""),
            Add("""{"kind":"hatch","pattern_name":"ANSI31","loops":[{"loop_type":7,"vertices":[{"point":[0,0]},{"point":[10,0],"bulge":1},{"point":[10,10]},{"point":[0,10]}]}]}"""));
        var kinds = (await Live.Entities(drawing)).ToLookup(e => (string)e["dxf_name"]! == "AcDbHatch", e => (string)e["handle"]!);
        var tied = Live.New("이음");
        await Did(drawing, tied, Tie(kinds[true].Single(), [.. kinds[false]]));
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
        var drawing = Live.New("크기");
        await Did(Live.Blank, drawing,
            Add(Line(-1, 0, 11, 0)), Add(Line(10, -1, 10, 11)), Add(Line(11, 10, -1, 10)), Add(Line(0, 11, 0, -1)), Add($$"""{"kind":"circle","center":[{{At(5)}},{{At(5)}},0],"radius":{{At(0.02)}}}"""),
            Add($$"""{"kind":"hatch","pattern_name":"SOLID","is_solid_fill":true,"loops":[{"loop_type":7,"vertices":[{"point":[0,0]},{"point":[{{At(10)}},0]},{"point":[{{At(10)}},{{At(10)}}]},{"point":[0,{{At(10)}}]}]},{"loop_type":22,"vertices":[{"point":[{{At(4.98)}},{{At(5)}}],"bulge":1},{"point":[{{At(5.02)}},{{At(5)}}],"bulge":1}]}]}"""));
        var kinds = (await Live.Entities(drawing)).ToLookup(e => (string)e["dxf_name"]! == "AcDbHatch", e => (string)e["handle"]!);
        var (sides, moved) = (kinds[false].ToArray(), Live.New("옮김"));
        await Did(drawing, moved, Tie(kinds[true].Single(), sides[..4], sides[4..]), Move(sides[1], -4 * size, 0));
        var hatch = await Hatch(moved);
        Assert.Equal(sides.Order(), Sources(hatch));
        Assert.Equal(6, hatch["loops"]![0]!["vertices"]!.AsArray().Max(v => (double)v!["point"]![0]!) / size, 6);
        Assert.Equal(2, hatch["loops"]!.AsArray().Count);
    }

    [Theory]
    [InlineData(1e-3)]
    [InlineData(1)]
    [InlineData(1e5)]
    public async Task A_hatch_tied_to_another_boundary_of_any_size_takes_its_shape_and_its_small_islands(double size)
    {
        string At(double value) => (value * size).ToString("R", CultureInfo.InvariantCulture);
        string Path(params double[] at) => string.Join(' ', at.Chunk(2).Select(p => $"{At(p[0])},{At(p[1])}"));
        var saved = Live.New("다른경계");
        await Did(Live.Blank, saved, Chain(Path(20, 0, 30, 0, 30, 10, 20, 10), true), Chain(Path(24.98, 4.98, 25.02, 4.98, 25.02, 5.02, 24.98, 5.02), true),
            Fill(Path(0, 0, 10, 0, 10, 10, 0, 10, 0, 0), Path(4, 4, 6, 4, 6, 6, 4, 6, 4, 4)), Tie(Made(2), [Made(0)], [Made(1)]));
        Assert.Equal([(20, 30), (24.98, 25.02)], Spans(await Hatch(saved), size).Order());
    }

    [Theory]
    [InlineData(0, 12, "5,5 9,5 9,9 5,9 5,5", "write.entity.region", """{"curves":["$island"]}""")]
    [InlineData(12, 20, "14,5 18,5 18,9 14,9 14,5", "write.entity.region", """{"curves":["$island"]}""")]
    [InlineData(0, 12, "4,9 8,9 8,12 4,12 4,9", "write.entity.text", """{"text":"AB","position":[5,10,0],"height":1}""")]
    [InlineData(12, 20, "14,9 18,9 18,12 14,12 14,9", "write.entity.text", """{"text":"AB","position":[15,10,0],"height":1}""")]
    public async Task A_hatch_tied_to_lines_it_shares_with_another_field_stays_in_its_own(double left, double right, string island, string op, string arguments)
    {
        var (made, tied, moved) = (Live.New("칸"), Live.New("칸묶음"), Live.New("칸옮김"));
        await Did(Live.Blank, made, Chain("0,0 20,0 20,20 0,20", true), Chain("12,-1 12,21"), Fill(string.Create(CultureInfo.InvariantCulture, $"{left},0 {right},0 {right},20 {left},20 {left},0"), island), Chain(island[..island.LastIndexOf(' ')], true));
        var parts = (await Live.Entities(made)).ToArray();
        string Handle(int part) => (string)parts[part]["handle"]!;
        var before = parts.Select(e => (string)e["handle"]!).ToHashSet();
        await Did(made, tied, LiveEngine.Make(op, arguments.Replace("$island", Handle(3))));
        var source = (string)(await Live.Entities(tied)).Single(e => !before.Contains((string)e["handle"]!))["handle"]!;
        await Did(tied, moved, Tie(Handle(2), [Handle(0), Handle(1)], [source]));
        Assert.Equal((left, right), Spans(await Hatch(moved)).MaxBy(s => s.Right - s.Left));
        var after = Live.New("칸따라옴");
        await Did(moved, after, Move(Handle(1), -1, 0));
        var hatch = await Hatch(after);
        Assert.Equal((left == 0 ? 0 : 11, left == 0 ? 11 : 20), Spans(hatch).MaxBy(s => s.Right - s.Left));
        Assert.Equal(2, Spans(hatch).Length);
        Assert.True((bool)hatch["is_associative"]!);
    }

    [Theory]
    [InlineData("transform.database.save_as", "")]
    [InlineData("transform.database.dxf_out", "")]
    [InlineData("transform.database.wblock_clone", "2DA 2DB 2DC 2DD 2E4")]
    public async Task A_drawing_that_is_exported_after_a_line_moved_holds_the_hatch_that_followed(string op, string handles)
    {
        var (saved, exported) = (Live.New("따라온뒤"), Path.ChangeExtension(Live.New("내보냄"), op.Contains("dxf") ? ".dxf" : ".dwg"));
        var arguments = new JsonObject { ["out"] = exported };
        if (handles.Length > 0) arguments["handles"] = new JsonArray([.. handles.Split(' ')]);
        await Did(Seed, saved, Move("2DB", -4, 0), new Step(op, arguments));
        Assert.Contains((await Live.Entities(exported)).Where(e => (string)e["dxf_name"]! == "AcDbHatch"), e => Boundary(e) == "7: [6,10,0] [0,10,0] [0,0,0] [6,0,0] [6,10,0]");
    }

    [Theory]
    [InlineData("modify.entity.copy_transformed", """{"handle":"2E4","translate":[100,0,0]}""", 100)]
    [InlineData("transform.database.deep_clone", """{"handle":"2E4"}""", 0)]
    public async Task A_copy_made_after_a_line_moved_has_the_shape_that_followed(string op, string arguments, double away)
    {
        var saved = Live.New("복사");
        var before = (await Live.Entities(Seed)).Select(e => (string)e["handle"]!).ToHashSet();
        await Did(Seed, saved, Move("2DB", -4, 0), LiveEngine.Make(op, arguments));
        var copy = Assert.Single(await Live.Entities(saved), e => (string)e["dxf_name"]! == "AcDbHatch" && !before.Contains((string)e["handle"]!));
        Assert.Equal([(away, away + 6)], Spans(copy));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(6)]
    [InlineData(16)]
    public async Task A_field_between_lines_keeps_its_side_and_its_island_whatever_its_loops_are_marked_as(int type)
    {
        var saved = Live.New("표시");
        await Did(Live.Blank, saved, Chain("0,0 10,0 10,10 0,10", true), Chain("5,-1 5,11"), Chain("1,4 3,4 3,6 1,6", true),
            Fill(type, "0,0 5,0 5,10 0,10 0,0", "1,4 3,4 3,6 1,6 1,4"), Tie(Made(3), [Made(0), Made(1)], [Made(2)]), Move(1, 1, 0));
        var hatch = await Hatch(saved);
        Assert.Equal([(0, 6), (1, 3)], Spans(hatch).Order());
        Assert.True((bool)hatch["is_associative"]!);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(16)]
    public async Task A_field_between_lines_whose_loops_are_made_of_edges_is_tied_and_followed(int type)
    {
        var saved = Live.New("변으로 된 고리");
        await Did(Live.Blank, saved, Chain("0,0 10,0 10,10 0,10", true), Chain("5,-1 5,11"), Add("""{"kind":"circle","center":[2,5,0],"radius":1}"""),
            Add($$"""
                {"kind":"hatch","pattern_name":"SOLID","is_solid_fill":true,"loops":[
                    {"loop_type":{{type}},"edges":[{"type":"line","start":[0,0],"end":[5,0]},{"type":"line","start":[5,0],"end":[5,10]},{"type":"line","start":[5,10],"end":[0,10]},{"type":"line","start":[0,10],"end":[0,0]}]},
                    {"loop_type":{{type}},"edges":[{"type":"arc","center":[2,5],"radius":1,"start_angle":0,"end_angle":6.283185307179586,"ccw":true}]}]}
                """),
            Tie(Made(3), [Made(0), Made(1)], [Made(2)]), Move(1, 1, 0));
        var hatch = await Hatch(saved);
        Assert.Contains((0, 6), Spans(hatch));
        Assert.Equal(2, hatch["loops"]!.AsArray().Count);
        Assert.True((bool)hatch["is_associative"]!);
    }

    [Fact]
    public async Task A_hatch_keeps_a_pattern_AutoCAD_does_not_know_while_it_is_tied_and_followed()
    {
        var (made, tied) = (Live.New("무늬"), Live.New("무늬묶음"));
        Step[] parts = [Chain("0,0 100,0 100,100 0,100", true), Chain("50,-1 50,101"), new("write.block.append_entity", new JsonObject
        {
            ["entity"] = new JsonObject
            {
                ["kind"] = "hatch", ["pattern_name"] = "PARITY_DASH", ["pattern_pat_path"] = Repository.At("tests", "fixtures", "PARITY_DASH.pat"), ["pattern_type"] = 2, ["pattern_scale"] = 3, ["pattern_angle"] = .3,
                ["loops"] = JsonNode.Parse("""[{"loop_type":2,"vertices":[{"point":[0,0]},{"point":[50,0]},{"point":[50,100]},{"point":[0,100]}]}]""")
            }
        })];
        await Did(Live.Blank, made, parts);
        await Did(Live.Blank, tied, [.. parts, Tie(Made(2), [Made(0), Made(1)]), Move(1, 7, 0)]);
        var (before, after) = (await Hatch(made), await Hatch(tied));
        Assert.Equal([(0, 57)], Spans(after));
        foreach (var name in new[] { "pattern_name", "pattern_type", "pattern_scale", "pattern_angle", "pattern_definitions" }) Assert.Equal(before[name]?.ToJsonString(), after[name]?.ToJsonString());
        Assert.NotEmpty(after["pattern_definitions"]!.AsArray());
    }

    [Fact]
    public async Task What_let_go_is_named_in_the_answer_to_an_operation_and_to_a_patch()
    {
        Live.NeedsAutocad();
        var open = Move("2DB", 40, 0).Args!.AsObject();
        var one = await Answer("cad.run_operation", new() { ["op_id"] = "modify.entity.transform", ["dwg"] = Seed, ["write_mode"] = "write_copy", ["args"] = open.DeepClone() });
        var patch = new JsonObject
        {
            ["schema"] = Names.Of("cad_patch.v1"), ["patch_id"] = "loose", ["idempotency_key"] = "loose", ["target_dwg"] = new JsonObject { ["staged_path"] = "staged_output.dwg" },
            ["operations"] = new JsonArray(new JsonObject { ["operation"] = "move_entity", ["args"] = open.DeepClone() }),
            ["postconditions"] = new JsonArray(new JsonObject { ["subject"] = "entity_count", ["op"] = "delta_eq", ["value"] = 0 }), ["policy"] = new JsonObject { ["staged_copy"] = true, ["write_mode"] = "write_copy" }
        };
        var many = await Answer("cad.patch_apply_staged", new() { ["patch"] = patch, ["dwg_path"] = Seed });
        Assert.Equal(["""["2E4"]""", """["2E4"]"""], new[] { one, many }.Select(a => a["associations_lost"]?.ToJsonString()));

        async Task<JsonObject> Answer(string tool, JsonObject given)
        {
            var folder = Path.Combine(Live.Folder, $"답 {Guid.NewGuid():N}");
            given[tool == "cad.run_operation" ? "out" : "out_dir"] = folder;
            var answer = await Tools.Find(tool)!.Answer(given, Live.Services, TestContext.Current.CancellationToken);
            Assert.True((string?)answer["status"] == "ok", answer.ToJsonString());
            return answer;
        }
    }

    [Theory]
    [InlineData(true, "[]")]
    [InlineData(false, """["2E4"]""")]
    public async Task What_let_go_is_named_only_when_the_drawing_kept_it(bool asked_to_save, string expected)
    {
        var body = await Live.Run(Seed, asked_to_save ? Live.New("멈춤") : null, Move("2DB", 40, 0), LiveEngine.Make("inspect.layers"), Erase("FFFF"));
        Assert.Equal(("ENTITY_NOT_FOUND", expected), ((string?)body["steps"]![2]!["error_code"], (body["associations_lost"] ?? new JsonArray()).ToJsonString()));
    }

    [Fact]
    public async Task A_layer_does_not_bound_a_hatch()
    {
        var saved = Live.New("레이어");
        var before = await Hatch(Seed, "2E4");
        var body = await Live.Run(new Order(Seed, [Tie("2E4", ["10"]), Move("2DC", 0, 1)], saved) { CarryOn = true });
        Assert.Equal("ASSOC_RELINK_INSERT_LOOP_FAILED", (string?)body["steps"]![0]!["error_code"]);
        Assert.Equal(Sources(before), Sources(await Hatch(saved, "2E4")));
    }

    [Fact]
    public async Task Sources_that_close_nothing_leave_the_hatch_as_it_was()
    {
        var saved = Live.New("그대로");
        var body = await Live.Run(new Order(Seed, [Tie("2E4", ["2DA", "2DB"]), Move("2DC", 0, 1)], saved) { CarryOn = true });
        Assert.Equal("ASSOC_RELINK_INSERT_LOOP_FAILED", (string?)body["steps"]![0]!["error_code"]);
        var hatch = await Hatch(saved, "2E4");
        Assert.Equal(["2DA", "2DB", "2DC", "2DD"], Sources(hatch));
        Assert.Equal("7: [10,11,0] [0,11,0] [0,0,0] [10,0,0] [10,11,0]", Boundary(hatch));
    }

    [Fact]
    public async Task A_hatch_whose_side_is_erased_keeps_its_shape_and_lets_go()
    {
        var saved = Live.New("지움");
        Assert.Equal(["2E4"], Lost(await Did(Seed, saved, Erase("2DB"))));
        var hatch = await Hatch(saved, "2E4");
        Assert.Equal(Corners(await Hatch(Seed, "2E4")), Corners(hatch));
        Assert.False((bool)hatch["is_associative"]!);
    }

    [Fact]
    public async Task One_line_bounds_the_loops_on_both_of_its_sides()
    {
        var saved = Live.New("양쪽");
        await Did(Live.Blank, saved, Chain("0,0 10,0 10,10 0,10", true), Chain("5,-1 5,11"), Fill("0,0 5,0 5,10 0,10 0,0", "5,0 10,0 10,10 5,10 5,0"),
            Tie(Made(2), [Made(0), Made(1)], [Made(0), Made(1)]), Move(1, 1, 0));
        var hatch = await Hatch(saved);
        Assert.Equal([(0, 6), (6, 10)], Spans(hatch));
        Assert.True((bool)hatch["is_associative"]!);
    }

    [Fact]
    public async Task A_hatch_stays_on_its_side_of_a_line_that_stops_on_the_point_AutoCAD_remembers_inside_it()
    {
        var saved = Live.New("안쪽점");
        await Did(Seed, saved, Move("2EE", 0, 1));
        var hatch = await Hatch(saved, "302");
        var arc = hatch["loops"]![0]!["edges"]!.AsArray().Single(e => (string)e!["type"]! == "ellipse")!;
        Assert.Equal((0.3398, 2.8018), (Math.Round((double)arc["start_angle"]!, 4), Math.Round((double)arc["end_angle"]!, 4)));
        Assert.True((bool)hatch["is_associative"]!);
    }

    [Fact]
    public async Task A_hatch_with_thousands_of_sides_is_followed()
    {
        var saved = Live.New("변많음");
        var points = string.Join(' ', Enumerable.Range(0, 4000).Select(i => (Far: 1000 - 5 * (i % 2), Turn: 2 * Math.PI * i / 4000)).Select(p => string.Create(CultureInfo.InvariantCulture, $"{p.Far * Math.Cos(p.Turn)},{p.Far * Math.Sin(p.Turn)}")));
        await Did(Live.Blank, saved, Chain(points, true), Fill(points), Tie(Made(1), [Made(0)]), Move(0, 7, 0));
        var hatch = await Hatch(saved);
        Assert.Equal([(-993, 1007)], Spans(hatch));
        Assert.True((bool)hatch["is_associative"]!);
    }

    [Fact]
    public async Task A_hatch_is_tied_to_thousands_of_separate_lines()
    {
        const int sides = 3000;
        var corners = Enumerable.Range(0, sides).Select(i => 2 * Math.PI * i / sides).Select(turn => string.Create(CultureInfo.InvariantCulture, $"{1000 * Math.Cos(turn)},{1000 * Math.Sin(turn)}")).ToArray();
        var saved = Live.New("선많음");
        await Did(Live.Blank, saved, [.. corners.Zip([.. corners.Skip(1), corners[0]], (start, end) => Add($$"""{"kind":"line","start":[{{start}},0],"end":[{{end}},0]}""")),
            Fill(string.Join(' ', corners)), Tie(Made(sides), [.. Enumerable.Range(0, sides).Select(Made)])]);
        var hatch = await Hatch(saved);
        Assert.Equal(sides, Sources(hatch).Length);
        Assert.True((bool)hatch["is_associative"]!);
    }

    [Theory]
    [InlineData(0.05, 0.0381, 0.1905)]
    [InlineData(0.127, 0.09525, 0)]
    public async Task A_line_that_misses_its_corner_does_not_hand_the_hatch_to_the_next_field(double line, double around, double followed)
    {
        var saved = Live.New("옆칸");
        await Did(Live.Blank, saved, Chain("0,9.525 25.4,9.525 25.4,-9.525 0,-9.525", true), Chain("3.175,-9.525 3.175,9.525"), Chain("22.225,-9.525 22.225,9.525"),
            Fill("0,-9.525 3.175,-9.525 3.175,9.525 0,9.525 0,-9.525", "22.225,-9.525 25.4,-9.525 25.4,9.525 22.225,9.525 22.225,-9.525"),
            Tie(Made(3), [Made(0), Made(1)], [Made(0), Made(2)]), Move(1, 0.254, line), Move(0, 0.1905, around));
        Assert.Equal(followed > 0 ? [(followed, 3.429), (22.225, 25.4 + followed)] : [(0, 3.175), (22.225, 25.4)], Spans(await Hatch(saved)));
    }

    [Fact]
    public async Task A_hatch_that_runs_along_its_new_sources_keeps_its_loops_as_they_are()
    {
        const string around = "4,1.171875 3.875,1.171875 2.5,1.171875 2.5,1.046875 2,1.046875 2,1.171875 0.53125,1.171875 0,1.171875 0,0.296875 1.125,0.296875 1.125,0.421875 1.375,0.421875 1.375,0.296875 4,0.296875 4,1.171875";
        var saved = Live.New("그대로이음");
        await Did(Live.Blank, saved,
            Chain("3.875,1.171875 4,1.171875 4,0.296875"), Chain("0,1.296875 0,1.546875 0.53125,1.546875 0.53125,1.171875 2,1.171875 2,1.546875 2.5,1.546875 2.5,1.171875 3.875,1.171875"), Chain("2,1.171875 2,1.046875 2.5,1.046875 2.5,1.171875"),
            Chain("2,1.21875 2,1.171875 0,1.171875 0,1.296875 -1.25,1.296875 -1.25,0.296875 0.379831794,0.296875 0.379831794,0.25 -1.296875,0.25 -1.296875,1.34375 0.578125,1.21875", true), Chain("0,0.296875 -1.25,0.296875 -1.25,1.296875 0,1.296875", true),
            Chain("1.125,0.296875 0,0.296875"), Chain("1.375,0.296875 1.375,0.421875 1.125,0.421875 1.125,0.296875"), Chain("3.125,0.296875 1.375,0.296875"), Chain("3.125,0.296875 4.5,0.296875"),
            Fill(around), Tie(Made(9), [.. Enumerable.Range(0, 9).Select(Made)]));
        var hatch = await Hatch(saved);
        Assert.Equal(around.Split(' '), Corners(hatch).Select(c => string.Create(CultureInfo.InvariantCulture, $"{c.X},{c.Y}")));
        Assert.True((bool)hatch["is_associative"]!);
    }

    [Fact]
    public async Task A_hatch_tied_again_after_its_boundary_moved_follows_it()
    {
        var saved = Live.New("다시이음");
        await Did(Seed, saved, Move("2DB", -4, 0), Tie("2E4", ["2DA", "2DB", "2DC", "2DD"]));
        var hatch = await Hatch(saved, "2E4");
        Assert.Equal([(0, 6)], Spans(hatch));
        Assert.Equal(["2DA", "2DB", "2DC", "2DD"], Sources(hatch));
    }

    [Fact]
    public async Task A_step_that_reads_or_exports_sees_the_hatch_where_its_boundary_went()
    {
        var (saved, given) = (Live.New("저장"), Live.New("내보냄"));
        var body = await Did(Seed, saved, Move("2DB", -4, 0), LiveEngine.Make("inspect.database.graph"), new Step("transform.database.save_as", new JsonObject { ["out"] = given }), Move("2DC", 0, 1));
        var read = body["steps"]![1]!["result"]!["entities"]!.AsArray().Single(e => (string)e!["handle"]! == "2E4")!;
        Assert.Equal([(0, 6)], Spans(read));
        Assert.Equal("7: [6,10,0] [0,10,0] [0,0,0] [6,0,0] [6,10,0]", Boundary(await Hatch(given, "2E4")));
        Assert.Equal("7: [6,11,0] [0,11,0] [0,0,0] [6,0,0] [6,11,0]", Boundary(await Hatch(saved, "2E4")));
    }

    [Fact]
    public async Task A_hatch_follows_in_a_drawing_that_was_saved_in_a_layout()
    {
        var (paper, saved) = (Live.New("배치"), Live.New("배치따라옴"));
        _ = await Did(Seed, null, LiveEngine.Make("inspect.layout.list"));
        await new Consoles(Live.Services.Home).Play(new Script(Seed, ["(setvar \"TILEMODE\" 0)", $"(command \"_.SAVEAS\" \"2018\" \"{paper.Replace('\\', '/')}\")", "QUIT"]) { Writes = true }, TestContext.Current.CancellationToken);
        Assert.False((bool)(await Did(paper, null, LiveEngine.Make("inspect.database.summary")))["steps"]![0]!["result"]!["tilemode"]!);
        await Did(paper, saved, Move("2DB", -4, 0));
        Assert.Equal([(0, 6)], Spans(await Hatch(saved, "2E4")));
    }
}
