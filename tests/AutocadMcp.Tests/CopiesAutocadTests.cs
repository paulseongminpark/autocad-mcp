using System.Text.Json.Nodes;
using AutocadMcp.Host;
using AutocadMcp.Ir;

namespace AutocadMcp.Tests;

[Trait("needs", "autocad")]
public sealed class CopiesAutocadTests(LiveEngine live) : IClassFixture<LiveEngine>
{
    static readonly string[] OfItsOwn =
    [
        "handle", "owner_handle", "extension_dictionary_handle", "block_record_handle", "dim_block_handle", "dim_block_name", "assoc_source_handles", "is_associative", "space", "layout", "measurement", "xdata"
    ];

    static string Fixture(string name) => Repository.At("tests", "fixtures", $"{name}.dwg");

    async Task<(string[] Clones, Dictionary<string, (string Code, string Value)[]> Records)> Cloned(string fixture, string handles)
    {
        var saved = live.New("복제");
        var body = await live.Did(Fixture(fixture), saved, new Step("transform.database.deep_clone", new JsonObject { ["handles"] = new JsonArray([.. handles.Split(' ').Select(h => (JsonNode)h)]) }));
        return ([.. body["steps"]![0]!["result"]!["clones"]!.AsArray().Select(clone => (string)clone!["clone_handle"]!)], await live.Records(saved));
    }

    [Theory]
    [InlineData("every_kind")]
    [InlineData("graph_kinds")]
    [InlineData("fields_seed")]
    [InlineData("followers_seed")]
    public async Task A_copy_holds_what_its_original_holds(string fixture)
    {
        var before = await live.Entities(Fixture(fixture));
        var saved = live.New("복사");
        var steps = (await live.Did(Fixture(fixture), saved, [.. before.Select(e => new Step("modify.entity.copy_transformed", new JsonObject { ["handle"] = (string)e["handle"]! }))]))["steps"]!.AsArray();
        var after = (await live.Entities(saved)).ToDictionary(e => (string)e["handle"]!);
        Assert.All(steps.Zip(before), pair => Assert.Equal(Content(pair.Second), Content(after[(string)pair.First!["result"]!["handle"]!])));

        static string Content(JsonObject entity) => new JsonObject(from part in entity where !OfItsOwn.Contains(part.Key) select KeyValuePair.Create(part.Key, Rounded(part.Value))).ToJsonString();

        static JsonNode? Rounded(JsonNode? value) => value switch
        {
            JsonObject o => new JsonObject(o.Select(p => KeyValuePair.Create(p.Key, Rounded(p.Value)))),
            JsonArray a => new JsonArray([.. a.Select(Rounded)]),
            JsonValue v when v.TryGetValue(out double number) => Math.Round(number, 9) + 0.0,
            JsonValue v when v.TryGetValue(out string? text) && text!.StartsWith("*T", StringComparison.Ordinal) => "*T",
            _ => value?.DeepClone()
        };
    }

    [Theory]
    [InlineData("283", "0")]
    [InlineData("283 279", "0")]
    [InlineData("283 279 27A 27B 27C", "1")]
    public async Task A_copied_hatch_is_tied_when_its_whole_boundary_was_copied_with_it(string handles, string tied)
    {
        var (clones, records) = await Cloned("followers_seed", handles);
        Assert.Equal(tied, records[clones[0]].First(pair => pair.Code == "71").Value);
        Assert.All(clones[1..], line => Assert.Equal(tied == "1" ? [clones[0]] : [], records[line].Within("ACAD_REACTORS")));
    }

    [Theory]
    [InlineData("294", 0)]
    [InlineData("294 292", 2)]
    [InlineData("294 292 293", 4)]
    public async Task A_copied_dimension_is_tied_to_what_was_copied_with_it(string handles, int points)
    {
        var (clones, records) = await Cloned("followers_seed", handles);
        var ties = records.Values.Where(r => r[0].Value == "DIMASSOC" && r.Last(pair => pair.Code == "330").Value == clones[0]).SelectMany(r => r).Where(pair => pair.Code == "331").Select(pair => pair.Value).ToArray();
        Assert.Equal(points, ties.Length);
        Assert.Empty(ties.Except(clones));
    }

    [Theory]
    [InlineData("327", 0)]
    [InlineData("327 328", 1)]
    public async Task A_copied_leader_points_from_the_text_that_was_copied_with_it(string handles, int texts)
    {
        var (clones, records) = await Cloned("followers_seed", handles);
        Assert.Equal(clones[1..], records[clones[0]].Where(pair => pair.Code == "340" && pair.Value != "0").Select(pair => pair.Value));
        Assert.Equal(texts, clones.Length - 1);
    }
}
