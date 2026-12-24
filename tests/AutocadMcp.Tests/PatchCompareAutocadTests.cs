using System.Text.Json.Nodes;
using AutocadMcp.Host;
using AutocadMcp.Ir;

namespace AutocadMcp.Tests;

[Trait("needs", "autocad")]
public sealed class PatchCompareAutocadTests
{
    static CancellationToken Stop => TestContext.Current.CancellationToken;

    static Services Real(string folder)
    {
        var home = new Home(Home.Find().Root, folder);
        try { _ = home.Autocad.Engine.Version; }
        catch (EngineFailure e) { Assert.Skip(e.Message); }
        return new(home, new Consoles(home));
    }

    static async Task<JsonObject> Apply(Services services, string drawing, string run, int grows, JsonObject step)
    {
        var patch = new JsonObject
        {
            ["schema"] = Names.Of("cad_patch.v1"),
            ["patch_id"] = Path.GetFileName(run),
            ["idempotency_key"] = Path.GetFileName(run),
            ["target_dwg"] = new JsonObject { ["staged_path"] = "staged_output.dwg" },
            ["operations"] = new JsonArray(step),
            ["postconditions"] = new JsonArray(new JsonObject { ["subject"] = "entity_count", ["op"] = "delta_eq", ["value"] = grows }),
            ["policy"] = new JsonObject { ["staged_copy"] = true, ["write_mode"] = "write_copy" }
        };
        var given = new JsonObject { ["patch"] = patch, ["dwg_path"] = drawing, ["out_dir"] = run };
        var answer = await Tools.Find("cad.patch_apply_staged")!.Answer(given, services, Stop);
        Assert.True((string?)answer["status"] == "ok", answer.ToJsonString());
        return answer;
    }

    [Fact]
    public async Task A_hatch_brings_its_own_pattern_whatever_another_drawing_called_by_that_name()
    {
        var folder = Scratch.New("hatch_pattern");
        var services = Real(folder);
        await Hatched(services, Path.Combine(folder, "first"), """[{"angle":0,"base":[0,0],"offset":[0,6],"dashes":[4,-2]}]""");
        await Hatched(services, Path.Combine(folder, "second"), """[{"angle":0,"base":[0,0],"offset":[0,3],"dashes":[4,-2]},{"angle":0.5,"base":[1,2],"offset":[-1,3],"dashes":[]}]""");
    }

    [Fact]
    public async Task A_hatch_keeps_the_name_of_its_pattern_with_the_comma_in_it()
    {
        var folder = Scratch.New("hatch_pattern");
        await Hatched(Real(folder), Path.Combine(folder, "o"), """[{"angle":0,"base":[0,0],"offset":[0,6],"dashes":[4,-2]}]""", "벽돌,큰");
    }

    static async Task Hatched(Services services, string run, string definitions, string called = "벽돌")
    {
        var pattern = JsonNode.Parse(definitions)!;
        var hatch = JsonNode.Parse("""{"kind":"hatch","pattern_type":1.0,"hatch_style":2.0,"loops":[{"loop_type":3.0,"vertices":[{"point":[0,0]},{"point":[10,0]},{"point":[10,10]},{"point":[0,10]}]}]}""")!;
        (hatch["pattern_name"], hatch["pattern_definitions"]) = (called, pattern);
        await Apply(services, Path.Combine(Repository.Root, "tests", "fixtures", "graph_kinds.dwg"), run, 0,
            new() { ["operation"] = "append_block_entity", ["args"] = new JsonObject { ["block_name"] = "K1", ["entity"] = hatch } });
        var graph = JsonNode.Parse(File.ReadAllText(Path.Combine(run, "post", "dwg_graph_ir.json")))!;
        var made = graph["block_definitions"]!.AsArray().SelectMany(b => b!["def_entities"]?.AsArray() ?? []).Select(e => e!["geometry"]).Single(g => (string?)g?["pattern_name"] == called)!["pattern_definitions"]!.AsArray();
        Assert.Equal(pattern.AsArray().Count, made.Count);
        foreach (var (asked, got) in pattern.AsArray().Zip(made))
            foreach (var (name, value) in asked!.AsObject())
                Assert.Equal([.. Numbers(value)], [.. Numbers(got![name])], (a, b) => Math.Abs(a - b) < 1e-6);

        static IEnumerable<double> Numbers(JsonNode? value) => value is JsonArray list ? list.Select(v => (double)v!) : [(double)value!];
    }

    static JsonNode Change(JsonObject answer) =>
        Assert.Single((JsonArray)JsonNode.Parse(File.ReadAllText((string)answer["diff"]!))!["changed_handles"]!)!;

    [Theory]
    [InlineData("every_kind")]
    [InlineData("graph_kinds")]
    [InlineData("graph_xrefs")]
    [InlineData("membership_xref_lost")]
    [InlineData("membership_cycle")]
    [InlineData("native_sample")]
    public async Task A_patch_that_only_makes_a_layer_changes_nothing_else(string fixture)
    {
        var folder = Scratch.New("patch");
        var services = Real(folder);
        var drawing = Path.Combine(services.Home.Root, "tests", "fixtures", fixture + ".dwg");
        var made = await Apply(services, drawing, Path.Combine(folder, "o"), 0, new JsonObject { ["step_id"] = "layer", ["operation"] = "create_layer", ["args"] = new JsonObject { ["name"] = "A-NEW" } });
        var diff = Json.ReadObject((string)made["diff"]!);
        Assert.Empty(diff["changed_handles"]!.AsArray());
        var change = Assert.Single(diff["table_changes"]!.AsArray())!;
        Assert.Equal(("layers", "added", "A-NEW"), ((string)change["table"]!, (string)change["change"]!, (string)change["name"]!));
        Assert.Equal("pass", (string?)made["validation_status"]);
    }

    [Fact]
    public async Task A_patch_leaves_the_walls_of_an_architectural_drawing_alone()
    {
        var folder = Scratch.New("patch");
        var line = new JsonObject { ["operation"] = "create_line", ["args"] = new JsonObject { ["start"] = new JsonArray(0, 0, 0), ["end"] = new JsonArray(10, 0, 0) } };
        var made = await Apply(Real(folder), new LiveEngine().Sample("Sample Drawings", "Stairs Roof Plan.dwg"), Path.Combine(folder, "o"), 1, line);
        Assert.Equal("added", (string?)Change(made)["change"]);
        Assert.Equal("pass", (string?)made["validation_status"]);
    }

    [Fact]
    public async Task A_drawing_kept_in_an_old_format_loses_nothing_when_it_is_patched()
    {
        var folder = Scratch.New("patch");
        var services = Real(folder);
        var (drawing, old) = (Path.Combine(folder, "now.dwg"), Path.Combine(folder, "old.dwg"));
        FileCopy.ByReading(Path.Combine(services.Home.Root, "tests", "fixtures", "graph_kinds.dwg"), drawing);
        await services.Engine.Play(new Script(drawing, [$"(command \"_.SAVEAS\" \"_2000\" \"{old.Replace('\\', '/')}\")"]) { Writes = true }, Stop);
        var made = await Apply(services, old, Path.Combine(folder, "o"), 0, new JsonObject { ["step_id"] = "layer", ["operation"] = "create_layer", ["args"] = new JsonObject { ["name"] = "A-NEW" } });
        Assert.Equal(("AC1015", "AC1032"), (Format(old), Format((string)made["staged_output"]!)));
        Assert.Equal("A-NEW", (string?)Assert.Single(Json.ReadObject((string)made["diff"]!)["table_changes"]!.AsArray())!["name"]);

        static string Format(string file)
        {
            using var from = File.OpenRead(file);
            var mark = new byte[6];
            from.ReadExactly(mark);
            return System.Text.Encoding.ASCII.GetString(mark);
        }
    }

    [Fact]
    public async Task A_real_patch_run_reports_the_added_line_and_then_the_xdata_only_change()
    {
        var folder = Scratch.New("patch");
        var services = Real(folder);
        var drawing = Path.Combine(folder, "blank.dwg");
        FileCopy.ByReading(Path.Combine(AppContext.BaseDirectory, "data", "blank.dwg"), drawing);
        var original = Digest.OfFile(drawing);
        var line = new JsonObject
        {
            ["layer"] = "A-WALL",
            ["start"] = new JsonObject { ["x"] = 0, ["y"] = 0, ["z"] = 0 },
            ["end"] = new JsonObject { ["x"] = 100, ["y"] = 0, ["z"] = 0 }
        };

        var drawn = await Apply(services, drawing, Path.Combine(folder, "draw"), 1,
            new JsonObject { ["step_id"] = "wall", ["operation"] = "create_line", ["args"] = line });
        var added = Change(drawn);
        var tagged = await Apply(services, (string)drawn["staged_output"]!, Path.Combine(folder, "tag"), 0, new JsonObject
        {
            ["step_id"] = "mark",
            ["operation"] = "set_entity_xdata_by_handle",
            ["args"] = new JsonObject
            {
                ["handle"] = (string)added["handle"]!,
                ["app_name"] = "COMPARE_TEST",
                ["values"] = new JsonArray(new JsonObject { ["code"] = 1000, ["value"] = "벽" })
            }
        });

        Assert.Equal("added", (string?)added["change"]);
        Assert.Equal(1, (int)drawn["diff_summary"]!["added"]!);
        Assert.Equal(1, (int)tagged["diff_summary"]!["modified"]!);
        Assert.Equal("xdata", (string?)Assert.Single((JsonArray)Change(tagged)["fields"]!)!["field"]);
        Assert.Equal(original, Digest.OfFile(drawing));
    }
}
