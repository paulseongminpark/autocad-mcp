using System.Text.Json.Nodes;
using AutocadMcp.Host;
using AutocadMcp.Ir;

namespace AutocadMcp.Tests;

[Trait("needs", "autocad")]
public sealed class SavingAutocadTests(LiveEngine live) : IClassFixture<LiveEngine>
{
    static readonly string[] HangOnOtherFiles = ["graph_xrefs", "membership_xref", "membership_xref_lost"];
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
        Assert.Contains("area 314.16 in named_before", Texts(before));
        Assert.Equal(Texts(before).Select(t => t.Replace("314.16", "1256.64")), Texts(await live.Entities(copy)));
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
