using System.Text.Json.Nodes;
using AutocadMcp.Host;
using AutocadMcp.Ir;

namespace AutocadMcp.Tests;

public sealed class SectionListTests
{
    internal static string Broken { get; } = Repository.At("tests", "fixtures", "no_section_0.dwg");
    internal static string Referring { get; } = Repository.At("tests", "fixtures", "no_section_0_references.dwg");
    readonly string folder = Scratch.New("sections");

    [Fact]
    public void Only_a_drawing_whose_list_lacks_its_first_entry_is_not_sound() =>
        Assert.Equal([Path.GetFileName(Broken), Path.GetFileName(Referring)], Directory.GetFiles(Repository.At("tests", "fixtures"), "*.dwg").Where(f => !SectionList.IsSound(f)).Select(Path.GetFileName));

    [Fact]
    public void A_mended_copy_is_sound_and_holds_every_page_as_it_was()
    {
        var (copy, before) = (Path.Combine(folder, "copy.dwg"), Digest.OfFile(Broken));
        SectionList.Mend(Broken, copy);
        Assert.True(SectionList.IsSound(copy));
        Assert.Equal(before, Digest.OfFile(Broken));
        var (was, now) = (File.ReadAllBytes(Broken), File.ReadAllBytes(copy));
        const int Front = 0x100, Head = 0x6C;
        Assert.True(was.AsSpan(Front..^Head).SequenceEqual(now.AsSpan(Front, was.Length - Head - Front)));
        Assert.True(now.AsSpan(0x80, Head).SequenceEqual(now.AsSpan(^Head..)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("AC1027")]
    [InlineData("AC1015 of another container")]
    public void What_is_not_understood_is_left_to_AutoCAD(string content)
    {
        var file = Path.Combine(folder, "other.dwg");
        File.WriteAllText(file, content);
        Assert.True(SectionList.IsSound(file));
    }

    [Fact]
    public void A_drawing_that_is_cut_short_is_left_to_AutoCAD()
    {
        var (whole, cut) = (File.ReadAllBytes(Broken), Path.Combine(folder, "cut.dwg"));
        for (var size = 0; size < whole.Length; size += 97)
        {
            File.WriteAllBytes(cut, whole[..size]);
            Assert.True(SectionList.IsSound(cut) || size > whole.Length - 0x200, $"{size}");
        }
    }
}

[Trait("needs", "autocad")]
public sealed class SectionListAutocadTests(LiveEngine live) : IClassFixture<LiveEngine>
{
    static string Broken => SectionListTests.Broken;

    async Task<JsonObject> Read(string drawing, bool asDocument = false) =>
        await live.Did(new Order(drawing, [LiveEngine.Make("inspect.database.graph")]) { AsDocument = asDocument });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_drawing_without_section_0_is_read_and_the_answer_says_how(bool asDocument)
    {
        var before = Digest.OfFile(Broken);
        var (sound, mended) = (await Read(Repository.At("tests", "fixtures", "membership_part.dwg"), asDocument), await Read(Broken, asDocument));
        foreach (var part in (string[])["entities", "blocks", "layers"]) Assert.Null(Trees.Difference(Graph(sound)[part], Graph(mended)[part]));
        Assert.Contains(SectionList.Mended(Broken), mended[Answer.Warnings]!.AsArray().Select(w => (string?)w));
        Assert.Null(sound[Answer.Warnings]);
        Assert.Equal(before, Digest.OfFile(Broken));

        static JsonNode Graph(JsonObject said) => said["steps"]![0]!["result"]!;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_it_refers_to_is_found_from_where_it_lies(bool asDocument)
    {
        var root = Scratch.New("references");
        var drawing = Put(SectionListTests.Referring, "host", "host.dwg");
        foreach (var at in (string[][])[["host", "beside.dwg"], ["host", "sub", "below.dwg"], ["refs", "next_door.dwg"], ["host", "away.dwg"]]) Put(Repository.At("tests", "fixtures", "membership_part.dwg"), at);
        foreach (var decoy in (string[])["below.dwg", "next_door.dwg"]) Put(live.Blank, "host", decoy);

        var graph = (await Read(drawing, asDocument))["steps"]![0]!["result"]!;
        Assert.Equal([("away", @".\away.dwg", "unloaded"), ("below", @".\sub\below.dwg", "resolved"), ("beside", @".\beside.dwg", "resolved"), ("next_door", @"..\refs\next_door.dwg", "resolved")],
            graph["xrefs"]!.AsArray().Select(x => ((string)x!["name"]!, (string)x["path"]!, (string)x["status"]!)).Order());
        Assert.Equal([("away", 0), ("below", 3), ("beside", 3), ("next_door", 3)],
            graph["block_table_records"]!.AsArray().Where(b => (bool)b!["is_xref"]!).Select(b => ((string)b!["name"]!, (int)b["entity_count"]!)).Order());

        string Put(string from, params string[] at) => SectionListAutocadTests.Put(from, [root, .. at]);
    }

    [Fact]
    public async Task A_font_beside_it_is_used()
    {
        live.NeedsAutocad();
        var (with, without) = (Put(SectionListTests.Referring, Scratch.New("with"), "a.dwg"), Put(SectionListTests.Referring, Scratch.New("without"), "a.dwg"));
        Put(Path.Combine(live.Services.Home.Autocad.At.Folder, "Fonts", "gothice.shx"), Path.GetDirectoryName(with)!, "beside.shx");
        Assert.Equal(await Width(with, false), await Width(with, true));
        Assert.NotEqual(await Width(with, false), await Width(without, false));

        async Task<double> Width(string drawing, bool asDocument) =>
            (double)(await live.Did(new Order(drawing, [LiveEngine.Make("inspect.entity.geomextents", """{"handle":"B6"}""")]) { AsDocument = asDocument }))["steps"]![0]!["result"]!["max"]![0]!;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Nothing_is_saved_over_it(bool asDocument)
    {
        var drawing = Put(Broken, Scratch.New("original"), "a.dwg");
        var before = Digest.OfFile(drawing);
        var body = await live.Run(new Order(drawing, [LiveEngine.Make("transform.database.save_as", new JsonObject { ["out"] = drawing, ["overwrite"] = true }.ToJsonString())]) { AsDocument = asDocument });
        Assert.Equal("ORIGINAL_WRITE_FORBIDDEN", (string?)body["steps"]![0]!["error_code"]);
        Assert.Equal(before, Digest.OfFile(drawing));
    }

    static string Put(string from, params string[] at)
    {
        var to = Path.Combine(at);
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        FileCopy.ByReading(from, to);
        return to;
    }

    [Fact]
    public async Task What_is_saved_from_it_is_sound()
    {
        var copy = live.New("saved");
        await live.Did(Broken, copy, LiveEngine.Make("write.entity.line", """{"start":[0,0,0],"end":[3,4,0],"layer":"0"}"""));
        Assert.True(SectionList.IsSound(copy));
    }

    [Fact]
    public async Task A_command_runs_on_a_copy_of_it()
    {
        live.NeedsAutocad();
        var told = await Tools.Find("cad.run_command_template")!.Answer(new JsonObject { ["template_id"] = "maintenance.drawing.audit", ["dwg"] = Broken }, live.Services, TestContext.Current.CancellationToken);
        Assert.True((string?)told["status"] == "ok", told.ToJsonString());
        Assert.Equal([SectionList.Mended(Broken)], told[Answer.Warnings]!.AsArray().Select(w => (string?)w));
    }

    [Fact]
    public async Task A_second_drawing_without_section_0_is_mended_too()
    {
        var body = await live.Did(live.Blank, live.New("inserted"), LiveEngine.Make("transform.database.insert_block", new JsonObject { ["name"] = "part", ["path"] = Broken }.ToJsonString()));
        Assert.Contains(SectionList.Mended(Broken), body["steps"]![0]![Answer.Warnings]!.AsArray().Select(w => (string?)w));
    }
}
