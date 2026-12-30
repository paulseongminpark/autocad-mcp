using System.Buffers.Binary;
using System.Text;
using System.Text.Json.Nodes;
using AutocadMcp.Host;
using AutocadMcp.Ir;

namespace AutocadMcp.Tests;

public class ComparingTests
{
    readonly string folder = Scratch.New("compare");

    static string Data(string name) => Repository.Data("compare", name);

    static JsonObject Expected(string name)
    {
        var python = (JsonObject)JsonNode.Parse(File.ReadAllText(Data(name)))!;
        if (python["summary"] is JsonObject summary) (summary["table_changes"], summary["paperspace_changes"], summary["block_changes"]) = (0, 0, 1);
        return python;
    }

    Task<JsonObject> Run(string tool, JsonObject given) =>
        Tools.Find(tool)!.Answer(given, new Services(new Home(folder), new NoEngine()), TestContext.Current.CancellationToken);

    Task<JsonObject> Diffed(string pre, string post, string? output = null)
    {
        var given = new JsonObject { ["pre_ir"] = pre, ["post_ir"] = post };
        if (output is not null) given["out"] = output;
        return Run("cad.diff_before_after", given);
    }

    Task<JsonObject> Drawn(string source, string? kind = null, string? route = null, string? id = null)
    {
        var given = new JsonObject { ["source_ref"] = source, ["out_dir"] = Path.Combine(folder, "picture") };
        if (kind is not null) given["kind"] = kind;
        if (route is not null) given["route"] = route;
        if (id is not null) given["artifact_id"] = id;
        return Run("cad.visual_report", given);
    }

    string File_(string name, string content)
    {
        var path = Path.Combine(folder, name);
        File.WriteAllText(path, content);
        return path;
    }

    static void Same(JsonNode? expected, JsonNode? actual) =>
        Assert.True(JsonNode.DeepEquals(expected, actual), $"expected {expected?.ToJsonString()}\nactual   {actual?.ToJsonString()}");

    [Fact]
    public async Task The_diff_is_the_one_python_gave_plus_the_changed_block_definitions()
    {
        var expected = Expected("diff.json");
        expected["before_ref"]!["ref"] = Data("pre.json");
        expected["after_ref"]!["ref"] = Data("post.json");

        var answer = await Diffed(Data("pre.json"), Data("post.json"));
        var blocks = (JsonArray)answer["block_changes"]!;
        answer.Remove("block_changes");
        answer["before_ref"]!["ref"] = Data("pre.json");
        answer["after_ref"]!["ref"] = Data("post.json");

        foreach (var key in (string[])["diff_id", "changed_handles", "summary", "layer_changes", "geometry_changes", "bbox_changes"])
            Same(expected[key], answer[key]);
        var changed = Assert.Single(blocks)!;
        Assert.Equal("문짝", (string?)changed["name"]);
        Assert.Equal(1, (int)changed["modified"]!);
    }

    [Theory]
    [InlineData("former.", Names.Written, 1)]
    [InlineData("former.", "former.", 0)]
    [InlineData(Names.Written, Names.Written, 0)]
    [InlineData("", Names.Written, 2)]
    public async Task A_record_of_version_1_beside_one_of_version_2_is_pointed_out(string before, string after, int warnings)
    {
        string Record(string by) => File_(by + Guid.NewGuid().ToString("N"), $$"""{"schema":"{{by}}dwg_graph_ir.v1","source":{},"entities":[]}""");
        Assert.Equal(warnings, (await Diffed(Record(before), Record(after)))["diagnostics"]!["warnings"]!.AsArray().Count);
    }

    [Fact]
    public async Task What_changed_in_tables_is_told_apart_from_entities()
    {
        string Ir(string name, string tables) => File_(name, $$"""{"entities":[],"layouts":[{"handle":"22","name":"Model"}],{{tables}}}""");
        var before = Ir("a.json", """
            "symbol_tables":{"layers":[{"handle":"10","name":"0","color_index":7},{"handle":"2A","name":"벽","color_index":1}],
            "viewports":[{"handle":"57","name":"*Active","height":340.3636363636364}],"block_table_records":[{"handle":"1F","name":"*Model_Space","entity_count":0},{"handle":"3C","name":"*D142"},{"handle":"3D","name":"*U3"}],"ucs":[]}
            """);
        var after = Ir("b.json", """
            "symbol_tables":{"layers":[{"handle":"10","name":"0","color_index":3},{"handle":"2B","name":"문","color_index":1}],
            "viewports":[{"handle":"57","name":"*Active","height":340.36363636363643}],"block_table_records":[{"handle":"1F","name":"*Model_Space","entity_count":4},{"handle":"3C","name":"*D63"},{"handle":"3D","name":"SEAL"}]}
            """);

        var answer = await Diffed(before, after);

        Assert.Equal(4, (int)answer["summary"]!["table_changes"]!);
        Same(JsonNode.Parse("""
            [{"table":"layers","change":"added","handle":"2B","name":"문"},
             {"table":"layers","change":"modified","handle":"10","name":"0","fields":[{"field":"color_index","before":7,"after":3}]},
             {"table":"layers","change":"removed","handle":"2A","name":"벽"},
             {"table":"block_table_records","change":"modified","handle":"3D","name":"SEAL","fields":[{"field":"name","before":"*U3","after":"SEAL"}]}]
            """), answer["table_changes"]);
        Assert.Empty((JsonArray)answer["changed_handles"]!);
    }

    [Theory]
    [InlineData(0, "entity", """ "radius":52.59059644884961,"normal":[1.6024688998136385e-17,1.6653345369646066e-16,-1.0] """, """ "radius":52.590596448849606,"normal":[1.6024688998136398e-17,1.6653345369646064e-16,-1.0] """)]
    [InlineData(1, "entity", """ "end":[100,0] """, """ "end":[100.000000001,0] """)]
    [InlineData(0, "entity", """ "block_name":"*U8","block_record_handle":"37" """, """ "block_name":"*U98","block_record_handle":"37" """)]
    [InlineData(0, "entity", """ "block_name":"*X|REF3","effective_name":"*X|REF3","block_record_handle":"37" """, """ "block_name":"*X|REF41","effective_name":"*X|REF41","block_record_handle":"37" """)]
    [InlineData(1, "entity", """ "block_name":"*U8","block_record_handle":"37" """, """ "block_name":"*U98","block_record_handle":"38" """)]
    [InlineData(1, "entity", """ "block_name":"*U8" """, """ "block_name":"*U98" """)]
    [InlineData(1, "entity", """ "block_name":"*U8","block_record_handle":"37" """, """ "block_name":"문","block_record_handle":"37" """)]
    [InlineData(0, "text_styles", """ "font_file":"ARIAL.TTF","big_font_file":"WHGTXT.SHX" """, """ "font_file":"arial.ttf","big_font_file":"whgtxt.shx" """)]
    [InlineData(0, "text_styles", """ "font_file":"","typeface":"돋움" """, """ "font_file":"Dotum.ttf","typeface":"돋움" """)]
    [InlineData(1, "text_styles", """ "font_file":"arial.ttf","typeface":"Arial","bold":false """, """ "font_file":"arialbd.ttf","typeface":"Arial","bold":true """)]
    [InlineData(1, "text_styles", """ "font_file":"","typeface":"" """, """ "font_file":"txt.shx","typeface":"" """)]
    [InlineData(1, "text_styles", """ "font_file":"Dotum.ttf","typeface":"돋움" """, """ "font_file":"Gulim.ttf","typeface":"굴림" """)]
    [InlineData(0, "block_table_records", """ "name":"*U8","is_anonymous":true """, """ "name":"*U98","is_anonymous":false """)]
    [InlineData(1, "block_table_records", """ "name":"문","is_anonymous":true """, """ "name":"문","is_anonymous":false """)]
    public async Task What_AutoCAD_writes_otherwise_when_it_saves_is_no_change(int changes, string place, string before, string after)
    {
        string Ir(string name, string of) => File_(name, place is "entity"
            ? $$$"""{"entities":[{"handle":"1","dxf_name":"X","space":"model","geometry":{"kind":"x",{{{of}}} } }]}"""
            : $$$"""{"entities":[],"symbol_tables":{"{{{place}}}":[{"handle":"1",{{{of}}} }]} }""");
        var summary = (await Diffed(Ir("a.json", before), Ir("b.json", after)))["summary"]!;
        Assert.Equal(changes, (int)summary["modified"]! + (int)summary["table_changes"]!);
    }

    [Fact]
    public async Task A_block_without_a_name_is_compared_with_itself_whatever_its_number()
    {
        string Ir(string name, params string[] blocks) => File_(name, $$"""{"entities":[],"block_definitions":[{{string.Join(",", blocks)}}]}""");
        string Block(string handle, string name, int size) =>
            $$$"""{"handle":"{{{handle}}}","name":"{{{name}}}","entities":[{"handle":"{{{handle}}}1","dxf_name":"CIRCLE","layer":"0","geometry":{"radius":{{{size}}} } }]}""";
        var before = Ir("a.json", Block("A", "*U1", 1), Block("B", "*U2", 2), Block("C", "*X|REF7", 3), Block("D", "문", 4), Block("G", "*D|REF1", 6));

        var renumbered = await Diffed(before, Ir("b.json", Block("B", "*U1", 2), Block("A", "*U9", 1), Block("C", "*X|REF5", 3), Block("D", "문", 4), Block("G", "*D|REF2", 8)));
        var changed = await Diffed(before, Ir("c.json", Block("B", "*U1", 7), Block("E", "*U2", 5), Block("C", "*X|REF5", 3), Block("F", "문", 4)));

        Assert.Empty((JsonArray)renumbered["block_changes"]!);
        Assert.Equal(["*U1 b", "*U1 ", "*U2 a"], ((JsonArray)changed["block_changes"]!).Select(b => $"{b!["name"]} {b["missing_side"]}"));
    }

    [Theory]
    [InlineData(4e-7, 0)]
    [InlineData(1.0, 8000)]
    public async Task Eight_thousand_lines_that_all_moved_are_compared_in_seconds(double by, int modified)
    {
        string Ir(string name, int first, double shift) => File_(name, $$"""{"entities":[],"block_definitions":[{"name":"문","entities":[{{string.Join(",", Enumerable.Range(0, 8000).Select(i =>
            $$$"""{"handle":"{{{first + i * 7919 % 8000:X}}}","dxf_name":"LINE","layer":"0","geometry":{"kind":"line","start":[{{{i * 3 + shift}}},0],"end":[{{{i * 3 + shift}}},9]}}"""))}}]}]}""");
        var (before, after) = (Ir("a.json", 0x100, 0), Ir("b.json", 0x100000, by));
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var changes = (JsonArray)(await Diffed(before, after))["block_changes"]!;

        Assert.Equal(modified, changes.Sum(b => (int)b!["modified"]!));
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 8);
    }

    [Fact]
    public async Task An_xdata_change_is_a_modification_but_row_key_order_and_app_order_are_not()
    {
        string Ir(string name, string xdata) => File_(name, $$"""{"entities":[{"handle":"1","dxf_name":"LINE","space":"model","xdata":{{xdata}}}]}""");
        var before = Ir("a.json", """[{"app":"A","rows":[{"code":1000,"value":"x"}]},{"app":"B","rows":[]}]""");

        var reordered = await Diffed(before, Ir("b.json", """[{"app":"B","items":[]},{"app":"A","rows":[{"value":"x","code":1000}]}]"""));
        var edited = await Diffed(before, Ir("c.json", """[{"app":"A","rows":[{"code":1000,"value":"y"}]},{"app":"B","rows":[]}]"""));

        Assert.Equal(0, (int)reordered["summary"]!["modified"]!);
        Assert.Equal("xdata", (string?)Assert.Single((JsonArray)Assert.Single((JsonArray)edited["changed_handles"]!)!["fields"]!)!["field"]);
    }

    [Theory]
    [InlineData("changed_handles", """{"handle":"1","dxf_name":"LINE","space":"model","color_index":3,"linetype":"ByLayer","lineweight":-1}""", "color_index")]
    [InlineData("changed_handles", """{"handle":"1","dxf_name":"LINE","space":"model","color_index":1,"linetype":"ByLayer","lineweight":-1,"visible":false}""", "visible")]
    [InlineData("paperspace_changes", """{"handle":"2","dxf_name":"LINE","space":"paper","layer":"B"}""", "layer")]
    [InlineData("block_changes", """{"handle":"3","dxf_name":"LINE","layer":"0","color_index":5}""", null)]
    public async Task Every_change_counts_wherever_it_is(string place, string changed, string? field)
    {
        string[] start = ["""{"handle":"1","dxf_name":"LINE","space":"model","color_index":1,"linetype":"ByLayer","lineweight":-1}""",
            """{"handle":"2","dxf_name":"LINE","space":"paper","layer":"A"}""", """{"handle":"3","dxf_name":"LINE","layer":"0","color_index":1}"""];
        string Ir(string name, string[] e) => File_(name, $$"""{"schema":"autocad_mcp.dwg_graph_ir.v1","entities":[{{e[0]}},{{e[1]}}],"block_definitions":[{"name":"문","entities":[{{e[2]}}]}]}""");
        var before = Ir("a.json", start);
        var after = Ir("b.json", [.. start.Select(e => e[..12] == changed[..12] ? changed : e)]);

        var answer = await Diffed(before, after, Path.Combine(folder, "out"));

        var row = Assert.Single((JsonArray)answer[place]!)!;
        if (field is not null) Assert.Equal(field, (string?)Assert.Single((JsonArray)row["fields"]!)!["field"]);
        Assert.Equal(1, ((string[])["modified", "paperspace_changes", "block_changes"]).Sum(k => (int)answer["summary"]![k]!));
        Assert.NotEqual((string?)(await Diffed(before, before))["diff_id"], place == "changed_handles" ? (string?)answer["diff_id"] : null);
    }

    [Theory]
    [InlineData("pre_ir_path", "post_ir_path")]
    [InlineData("pre", "post")]
    public async Task The_diff_takes_its_old_argument_names(string pre, string post)
    {
        var answer = await Run("cad.diff_before_after", new JsonObject { [pre] = Data("pre.json"), [post] = Data("post.json") });
        Assert.Equal(1, (int)answer["summary"]!["added"]!);
    }

    [Fact]
    public async Task The_diff_is_written_where_asked()
    {
        var answer = await Diffed(Data("pre.json"), Data("post.json"), Path.Combine(folder, "out"));
        var written = (JsonObject)JsonNode.Parse(File.ReadAllText((string)answer["diff_ref"]!))!;
        answer.Remove("diff_ref");
        Same(answer, written);
    }

    [Fact]
    public void A_patch_run_gets_the_python_summary_and_the_saved_diff()
    {
        var saved = Path.Combine(folder, "run", "cad_diff.json");

        var summary = PatchParts.Real.Compare(Data("pre.json"), Data("post.json"), saved);

        Same(Expected("diff.json")["summary"], summary);
        var written = (JsonObject)JsonNode.Parse(File.ReadAllText(saved))!;
        Same(Expected("diff.json")["changed_handles"], written["changed_handles"]);
        Assert.Equal("문짝", (string?)Assert.Single((JsonArray)written["block_changes"]!)!["name"]);
        Assert.Throws<InvalidDataException>(() => PatchParts.Real.Compare(Data("pre.json"), File_("empty.json", "{}"), saved));
    }

    [Fact]
    public async Task A_missing_drawing_record_blocks_the_diff()
    {
        var answer = await Diffed(Data("pre.json"), Path.Combine(folder, "none.json"), Path.Combine(folder, "out"));
        Assert.Equal("blocked", (string?)answer["status"]);
        Assert.Equal("pre_ir or post_ir file not found", (string?)answer["reason"]);
        Assert.False(Directory.Exists(Path.Combine(folder, "out")));
    }

    [Theory]
    [InlineData("{not json", "is not valid JSON")]
    [InlineData("""{"schema":"x"}""", "is not a dwg_graph_ir.v1 IR (no entities[])")]
    [InlineData("[]", "is not a dwg_graph_ir.v1 IR (no entities[])")]
    public async Task A_file_that_is_not_a_drawing_record_is_an_error_not_an_empty_diff(string content, string reason)
    {
        var answer = await Diffed(Data("pre.json"), File_("bad.json", content), Path.Combine(folder, "out"));
        Assert.Equal("error", (string?)answer["status"]);
        Assert.StartsWith($"post_ir {reason}", (string?)answer["reason"]);
        Assert.False(Directory.Exists(Path.Combine(folder, "out")));
    }

    [Fact]
    public async Task The_svg_is_the_one_python_drew()
    {
        var answer = await Drawn(Data("pre.json"), "svg", id: "mine");
        Assert.Equal("ok", (string?)answer["status"]);
        Assert.Equal("mine", (string?)answer["artifact_id"]);
        var made = Assert.Single((JsonArray)answer["refs"]!)!;
        Assert.Equal("image/svg+xml", (string?)made["media_type"]);
        Assert.Equal(File.ReadAllText(Data("pre.svg")).ReplaceLineEndings("\n"), File.ReadAllText((string)made["ref"]!));
        Assert.Equal(12, (int)answer["diagnostics"]!["before"]!["entity_count"]!);
    }

    [Theory]
    [InlineData(null, "png", "image/png", new byte[] { 0x89, 0x50, 0x4E, 0x47 })]
    [InlineData("png", "png", "image/png", new byte[] { 0x89, 0x50, 0x4E, 0x47 })]
    [InlineData("jpg", "jpg", "image/jpeg", new byte[] { 0xFF, 0xD8, 0xFF })]
    [InlineData("pdf", "pdf", "application/pdf", new byte[] { 0x25, 0x50, 0x44, 0x46 })]
    public async Task A_picture_of_the_asked_kind_is_really_made(string? asked, string kind, string media, byte[] start)
    {
        var answer = await Drawn(Data("pre.json"), asked);

        Assert.Equal("ok", (string?)answer["status"]);
        Assert.Equal(kind, (string?)answer["kind"]);
        Assert.Equal(media, (string?)answer["media_type"]);
        var refs = (JsonArray)answer["refs"]!;
        Assert.Equal([media, "image/svg+xml"], refs.Select(r => (string)r!["media_type"]!));
        var made = File.ReadAllBytes((string)refs[0]!["ref"]!);
        Assert.Equal(start, made[..start.Length]);
        Assert.Equal(made.LongLength, (long)refs[0]!["byte_size"]!);
        Assert.True((int)answer["width"]! > 0 && (int)answer["height"]! > 0);
        if (kind == "png")
        {
            Assert.Equal((int)answer["width"]!, BinaryPrimitives.ReadInt32BigEndian(made.AsSpan(16)));
            Assert.Equal((int)answer["height"]!, BinaryPrimitives.ReadInt32BigEndian(made.AsSpan(20)));
        }
    }

    [Theory]
    [InlineData("source")]
    [InlineData("ir")]
    [InlineData("dwg")]
    public async Task The_picture_takes_its_old_argument_names(string name)
    {
        var answer = await Run("cad.visual_report", new JsonObject { [name] = Data("pre.json"), ["kind"] = "svg" });
        Assert.Equal("ok", (string?)answer["status"]);
        Assert.StartsWith(Path.Combine(folder, "runs", "visual_report_"), (string?)answer["run_dir"]);
    }

    [Theory]
    [InlineData("svg", "image/svg+xml")]
    [InlineData("diff_overlay", "image/png")]
    [InlineData("pdf", "application/pdf")]
    public async Task What_a_change_did_is_drawn_in_red_over_the_drawing_after_it(string kind, string media)
    {
        var answer = await Run("cad.visual_report", new JsonObject { ["source_ref"] = Data("pre.json"), ["post_ir"] = Data("post.json"), ["kind"] = kind, ["out_dir"] = Path.Combine(folder, "picture") });

        Assert.Equal("ok", (string?)answer["status"]);
        Assert.Equal("diff_overlay", (string?)answer["kind"]);
        Assert.Equal(media, (string?)answer["media_type"]);
        var files = ((JsonArray)answer["refs"]!).ToLookup(r => (string)r!["role"]!, r => (string)r!["ref"]!);
        foreach (var role in (string[])["before", "after", "overlay"]) Assert.True(new FileInfo(Assert.Single(files[role])).Length > 0);
        var overlay = File.ReadAllText(Path.Combine(folder, "picture", "overlay.svg"));
        Assert.Equal(["A2", "A3", "B1", "D1", "N1"], Red(overlay));
        Assert.Empty(Red(File.ReadAllText(Path.Combine(folder, "picture", "after.svg"))));
        Assert.Equal(5, (int)answer["diagnostics"]!["overlay"]!["highlighted"]!);
        Same(Expected("diff.json")["summary"], answer["diagnostics"]!["changes"]);
        Same(Expected("diff.json")["changed_handles"], JsonNode.Parse(File.ReadAllText(Assert.Single(files["diff"])))!["changed_handles"]);
    }

    [Theory]
    [InlineData(null, "ok", "before.svg", "A2")]
    [InlineData("post.json", "ok", "overlay.svg", "A2")]
    [InlineData(null, "partial", "before.svg", "A2", "FFFF")]
    public async Task Entities_can_be_asked_for_in_red(string? after, string status, string file, params string[] handles)
    {
        var given = new JsonObject { ["source_ref"] = Data("pre.json"), ["kind"] = "svg", ["out_dir"] = Path.Combine(folder, "picture"), ["highlight_handles"] = new JsonArray([.. handles.Select(h => JsonValue.Create("0" + h.ToLowerInvariant()))]) };
        if (after is not null) given["post_ir"] = Data(after);

        var answer = await Run("cad.visual_report", given);

        Assert.Equal(status, (string?)answer["status"]);
        Assert.Equal(["A2"], Red(File.ReadAllText(Path.Combine(folder, "picture", file))));
    }

    static string[] Red(string svg) => [.. System.Text.RegularExpressions.Regex.Matches(svg, "class=\"hl\" data-handle=\"([^\"]+)\"").Select(m => m.Groups[1].Value).Order(StringComparer.Ordinal)];

    [Theory]
    [InlineData(null, "blocked", "diff_overlay needs post_ir")]
    [InlineData("none.json", "blocked", "post_ir not found")]
    [InlineData("bad.json", "error", "post_ir is not a dwg_graph_ir.v1 IR")]
    public async Task An_overlay_without_a_drawing_record_after_the_change_is_not_drawn(string? after, string status, string reason)
    {
        File_("bad.json", "{}");
        var given = new JsonObject { ["source_ref"] = Data("pre.json"), ["kind"] = "diff_overlay", ["out_dir"] = Path.Combine(folder, "picture") };
        if (after is not null) given["post_ir_path"] = Path.Combine(folder, after);

        var answer = await Run("cad.visual_report", given);

        Assert.Equal(status, (string?)answer["status"]);
        Assert.StartsWith(reason, (string?)answer["reason"]);
        Assert.False(Directory.Exists(Path.Combine(folder, "picture")));
    }

    [Theory]
    [InlineData("hologram", null)]
    [InlineData("png", "accoreconsole_plot")]
    public async Task What_cannot_be_drawn_is_not_reported_as_drawn(string kind, string? route)
    {
        var answer = await Drawn(Data("pre.json"), kind, route);

        Assert.Equal("not_implemented", (string?)answer["status"]);
        Assert.Equal("other", (string?)answer["kind"]);
        Assert.Empty((JsonArray)answer["refs"]!);
        Assert.False(Directory.Exists(Path.Combine(folder, "picture")));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("ir_svg")]
    [InlineData("ir")]
    public async Task The_ir_route_can_be_named_and_is_recorded_as_given(string? route)
    {
        var answer = await Drawn(Data("pre.json"), "svg", route);
        Assert.Equal("ok", (string?)answer["status"]);
        Assert.Equal(route, (string?)answer["route"]);
    }

    [Fact]
    public async Task A_missing_source_blocks_the_picture()
    {
        var answer = await Drawn(Path.Combine(folder, "none.json"));
        Assert.Equal("blocked", (string?)answer["status"]);
        Assert.Equal("source_ref not found", (string?)answer["reason"]);
        Assert.Empty((JsonArray)answer["refs"]!);
    }

    [Theory]
    [InlineData("AC1032\u0000\u0001binary")]
    [InlineData("""{"entities":3}""")]
    public async Task A_source_that_is_not_a_drawing_record_is_an_error(string content)
    {
        var answer = await Drawn(File_("bad.dwg", content));
        Assert.Equal("error", (string?)answer["status"]);
        Assert.Empty((JsonArray)answer["refs"]!);
    }

    [Fact]
    public async Task A_blank_picture_of_a_drawing_with_entities_is_partial()
    {
        var answer = await Drawn(File_("blank.json", """{"entities":[{"handle":"1","geometry":{"kind":"hatch"}}]}"""));
        Assert.Equal("partial", (string?)answer["status"]);
    }

    [Fact]
    public async Task Text_outside_ascii_reaches_the_svg_unchanged()
    {
        var answer = await Drawn(Data("pre.json"), "svg");
        var svg = File.ReadAllText((string)answer["refs"]![0]!["ref"]!, Encoding.UTF8);
        Assert.Contains("방 101 &lt;A&amp;B&gt;", svg);
    }
}
