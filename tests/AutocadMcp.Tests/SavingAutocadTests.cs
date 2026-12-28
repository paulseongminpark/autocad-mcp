using System.Text.Json.Nodes;
using AutocadMcp.Host;
using AutocadMcp.Ir;

namespace AutocadMcp.Tests;

[Trait("needs", "autocad")]
public sealed class SavingAutocadTests(LiveEngine live) : IClassFixture<LiveEngine>
{
    static readonly string[] HangOnOtherFiles = ["graph_xrefs", "membership_ring", "membership_xref", "membership_xref_lost", "no_section_0_references"];
    static readonly string[] MeasuredDifferently = ["graph_shown", "membership_cycle", "unseen_parts"];

    public static TheoryData<string> OnTheirOwn => [.. ReadingAutocadTests.Fixtures.Select(f => f.Data).Except(HangOnOtherFiles)];

    async Task<JsonObject> Held(string drawing)
    {
        var args = new JsonObject { ["dwg"] = drawing, ["out"] = Path.Combine(live.Folder, $"held {Guid.NewGuid():N}") };
        var read = await Tools.Find("cad.inspect_drawing")!.Answer(args, live.Services, TestContext.Current.CancellationToken);
        var held = Json.ReadObject((string)read["dwg_graph_ir"]!);
        foreach (var identity in (string[])["source", "producer"]) held.Remove(identity);
        return held;
    }

    Task Save(string drawing, string copy, bool overwrite = false) =>
        live.Did(drawing, null, new Step("transform.database.save_as", new JsonObject { ["out"] = copy, ["overwrite"] = overwrite }));

    static double[] Box(JsonNode extents) => [.. ((string[])["extmin", "extmax"]).SelectMany(corner => extents[corner]!.AsArray().Select(v => (double)v!))];

    [Theory]
    [MemberData(nameof(OnTheirOwn))]
    public async Task A_saved_copy_holds_what_the_drawing_holds(string fixture)
    {
        var (original, copy) = (Repository.At("tests", "fixtures", fixture + ".dwg"), live.New(fixture));
        await Save(original, copy);
        var (was, now) = (await Held(original), await Held(copy));
        if (!MeasuredDifferently.Contains(fixture))
            Assert.All(Box(now["database"]!["extents"]!).Zip(Box(now["database"]!["extents_stored"]!)), v => Assert.Equal(v.First, v.Second, 6));
        foreach (var side in (JsonObject[])[was, now]) side["database"]!.AsObject().Remove("extents_stored");
        Assert.Null(Trees.Difference(was, now));
    }

    [Fact]
    public async Task Saving_over_an_earlier_copy_keeps_it_as_bak()
    {
        var copy = live.New("copy");
        await Save(live.Blank, copy);
        var first = Digest.OfFile(copy);
        await Save(Repository.At("tests", "fixtures", "geometry_shapes.dwg"), copy, overwrite: true);
        Assert.Equal(first, Digest.OfFile(Path.ChangeExtension(copy, ".bak")));
        Assert.NotEqual(first, Digest.OfFile(copy));
    }

    [Fact]
    public async Task Saving_computes_the_fields_of_the_drawing_and_leaves_those_that_ask_an_open_document()
    {
        var (seed, copy) = (Repository.At("tests", "fixtures", "fields_seed.dwg"), live.New("copy"));
        var before = await live.Entities(seed);
        string[] Texts(IEnumerable<JsonObject> entities) => [.. entities.Select(e => (string?)e["text"]).OfType<string>()];
        var circle = before.Single(e => e.ContainsKey("radius"));
        await live.Did(seed, copy, LiveEngine.Make("automate.property.set", $$"""{"handle":"{{circle["handle"]}}","property":"Radius","value":"20"}"""));
        Assert.Contains("area 314.16 in fields_seed", Texts(before));
        Assert.Equal(Texts(before).Select(t => t.Replace("314.16", "1256.64")), Texts(await live.Entities(copy)));
    }

    [Fact]
    public async Task Fields_are_computed_whatever_version_their_evaluator_is_named_after()
    {
        var (seed, exchanged, copy) = (live.New("필드"), Path.ChangeExtension(live.New("속성"), ".dxf"), live.New("copy"));
        await live.Did(live.Blank, seed, LiveEngine.Make("write.block.append_entity", """{"entity":{"kind":"circle","center":[0,0,0],"radius":10}}"""));
        string[] codes =
        [
            .. ((string[])["AcObjProp", "AcObjProp.16.2"]).Select(by => $"""%<\\{by} Object(%<\\_ObjId " id ">%).Area \\f \"%lu2%pr2\">%"""),
            .. ((string[])["AcVar Author", "AcVar.17.0 Author", "AcVar.17.0 Filename"]).Select(asked => $@"%<\\{asked}>%")
        ];
        var played = await live.Services.Engine.Play(new Script(seed,
        [
            """(defun number (s / n c) (setq n 0.0) (foreach c (vl-string->list (strcase s)) (setq n (+ (* n 16.0) (if (> c 57) (- c 55) (- c 48))))) (rtos n 2 0))""",
            """(setq name (vl-prin1-to-string (ssname (ssget "_X" '((0 . "CIRCLE"))) 0)) id (number (vl-string-trim " >" (substr name (+ 2 (vl-string-search ":" name))))))""",
            .. codes.Select((code, i) => $"""(command "_.-MTEXT" "0,{-10 * i}" "_H" 2.5 "300,{-10 * i - 8}" (strcat "{code}") "")"""),
            "_.QSAVE", "QUIT"
        ]) { Writes = true }, TestContext.Current.CancellationToken);
        Assert.True(played.ExitCode == 0, played.Output);
        await live.Did(seed, null, new Step("transform.database.dxf_out", new JsonObject { ["out"] = exchanged }));
        await File.WriteAllTextAsync(exchanged, (await File.ReadAllTextAsync(exchanged, TestContext.Current.CancellationToken)).Replace("  9\r\n$LASTSAVEDBY", "  9\r\n$AUTHOR\r\n  1\r\n새 사람\r\n  9\r\n$LASTSAVEDBY"), TestContext.Current.CancellationToken);
        var before = Texts(await live.Entities(exchanged));
        await live.Did(exchanged, copy, new Step("automate.property.set", new JsonObject { ["handle"] = Circle(await live.Entities(exchanged)), ["property"] = "Radius", ["value"] = "20" }));
        Assert.Equal(["314.16", "314.16"], before[..2]);
        Assert.Equal(["1256.64", "1256.64", "새 사람", "새 사람", before[4]], Texts(await live.Entities(copy)));

        static string[] Texts(IEnumerable<JsonObject> entities) => [.. entities.Select(e => (string?)e["text"]).OfType<string>()];
        static string Circle(IEnumerable<JsonObject> entities) => (string)entities.Single(e => e.ContainsKey("radius"))["handle"]!;
    }

    [Fact]
    public async Task An_order_that_AutoCAD_needs_twice_saves_its_copy_once()
    {
        var copy = live.New("copy");
        await Save(live.Blank, copy);
        var first = Digest.OfFile(copy);
        await live.Did(live.Blank, null, new Step("transform.database.save_as", new JsonObject { ["out"] = copy, ["overwrite"] = true }), LiveEngine.Make("inspect.database.sysvar", """{"name":"CLAYER"}"""));
        Assert.Equal(first, Digest.OfFile(Path.ChangeExtension(copy, ".bak")));
    }
}
