using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AutocadMcp.Host;

namespace AutocadMcp.Tests;

[Trait("needs", "autocad")]
public sealed partial class PropertyTests(LiveEngine live) : IClassFixture<LiveEngine>
{
    const int Last = 0x400;
    const string Unsettled = "?";

    sealed record Property(string Name, string Type, bool Fixed, string? Value);

    static Step Look(string handle) => new("inspect.entity.properties", new JsonObject { ["handle"] = handle });
    static Step Set(string handle, string property, string value) => new("automate.property.set", new JsonObject { ["handle"] = handle, ["property"] = property, ["value"] = value });

    static Dictionary<string, Property> Table(JsonNode? step) =>
        step?["result"]?["properties"]?.AsArray().Select(p => new Property((string)p!["name"]!, (string)p["value_type"]!, (bool)p["read_only"]!, (string?)p["value_string"])).ToDictionary(p => p.Name) ?? [];

    static string? Other(Property p) => p switch
    {
        { Fixed: true } or { Value: null } or { Type: "AcDbObjectId" } => null,
        { Type: "bool" } => p.Value == "1" ? "0" : "1",
        { Type: "AcString" } => p.Value + "X",
        { Type: "AcCmColor" } => p.Value == "3" ? "4" : "3",
        { Type: "int" } => (int.Parse(p.Value, CultureInfo.InvariantCulture) + 1).ToString(CultureInfo.InvariantCulture),
        { Type: "double" or "float" or "AcGePoint2d" or "AcGePoint3d" or "AcGeVector3d" or "AcGeScale3d" } => string.Join(',', p.Value.Split(' ').Select(n => Math.Round(double.Parse(n, CultureInfo.InvariantCulture) / 2 + 0.25, 6).ToString(CultureInfo.InvariantCulture))),
        _ => Unsettled
    };

    [GeneratedRegex(@"(-?\d+) \(")] private static partial Regex Choice();

    [Theory]
    [InlineData("every_kind", "AcDbLight.LampIntensity", "AcDbRotatedDimension.Dimexe")]
    [InlineData("graph_kinds", "AcDbRasterVariables.ImageQuality")]
    public async Task Every_property_that_was_set_is_in_the_saved_drawing(string name, params string[] among)
    {
        var drawing = Fixture(name);
        Step[] all = [.. Enumerable.Range(1, Last).Select(h => Look(h.ToString("X", CultureInfo.InvariantCulture)))];
        var before = (await live.Run(drawing, null, all))["steps"]!.AsArray();
        var kinds = before.Index().Where(s => s.Item!["result"]?["class"] is not null).DistinctBy(s => (string)s.Item!["result"]!["class"]!)
            .Select(s => (Kind: (string)s.Item!["result"]!["class"]!, Handle: (string)all[s.Index].Args!["handle"]!, Had: Table(s.Item))).ToArray();
        var checks = await Task.WhenAll(kinds.Select(k => Check(drawing, k.Kind, k.Handle, k.Had)));
        string[] lost = [.. checks.SelectMany(c => c.Lost)];
        Assert.True(lost.Length == 0, string.Join('\n', lost));
        Assert.Empty(among.Except(checks.SelectMany(c => c.Kept)));
        TestContext.Current.SendDiagnosticMessage($"{name}: {kinds.Length} kinds, {checks.Sum(c => c.Kept.Length)} properties kept");
        Assert.Equal(before.ToJsonString(), (await live.Run(drawing, null, all))["steps"]!.ToJsonString());
    }

    static string Fixture(string name) => Repository.At("tests", "fixtures", name + ".dwg");

    static string?[] Warnings(JsonObject body) => [.. body["steps"]!.AsArray().Append(body).SelectMany(s => s!["warnings"] as JsonArray ?? []).Select(w => (string?)w)];

    [Theory]
    [InlineData("94", "UpperRightCorner", "2,2", "UpperRightCorner of 94 is 1.000000 1.000000 in the saved drawing, not 2.000000 2.000000")]
    [InlineData("94", "UpperRightCorner", "0.5,0.5", null)]
    [InlineData("283", "TextPosition", "0,0,0", "TextPosition of 283 is 10.704775 0.000000 0.000000, not 0.000000 0.000000 0.000000")]
    [InlineData("283", "TextPosition", "5,5,0", null)]
    [InlineData("314", "Normal", "1,1,2", "Normal of 314 is 0.000000 0.000000 1.000000, not 0.408248 0.408248 0.816497")]
    public async Task A_value_that_AutoCAD_changes_after_the_step_is_named(string handle, string property, string value, string? warning)
    {
        foreach (var after in (Step[][])[[], [LiveEngine.Make("inspect.layers")], [LiveEngine.Make("modify.entity.transform", """{"handle":"27B","translate":[0,-2,0]}""")]])
            Assert.Equal(warning is null ? [] : [warning], Warnings(await live.Did(Fixture("associations_seed"), live.New("속성"), [Set(handle, property, value), .. after])));
    }

    [Theory]
    [InlineData("associations_seed", "283", "TextPosition", "5,-9,0", "modify.entity.transform", """{"handle":"279","translate":[0,3,0]}""")]
    [InlineData("associations_seed", "29F", "XLine2Point", "2,2,2", "modify.entity.transform", """{"handle":"27B","translate":[0,-2,0]}""")]
    [InlineData("associations_seed", "29A", "Attachment", "1", "modify.entity.transform", """{"handle":"27A","translate":[2.5,3,0]}""")]
    [InlineData("followers_seed", "294", "XLine2End", "2,2,2", "modify.entity.transform", """{"handle":"293","translate":[1,0,0]}""")]
    [InlineData("text_fonts", "8B", "Rotation", "1.0", "modify.entity.erase", """{"handle":"89"}""")]
    public async Task A_value_that_goes_with_what_a_later_step_does_is_not(string name, string handle, string property, string value, string operation, string args)
    {
        foreach (var between in (Step[][])[[], [LiveEngine.Make("inspect.layers")]])
            Assert.Empty(Warnings(await live.Did(Fixture(name), live.New("속성"), [Set(handle, property, value), .. between, LiveEngine.Make(operation, args)])));
    }

    [Theory]
    [InlineData("*Model_Space")]
    [InlineData("BAR")]
    public async Task The_block_a_dimension_is_drawn_into_is_not_exchanged(string block)
    {
        var graph = (await live.Did(Fixture("followers_seed"), null, LiveEngine.Make("inspect.database.graph")))["steps"]![0]!["result"]!;
        var other = (string)graph["block_table_records"]!.AsArray().Single(b => string.Equals((string?)b!["name"], block, StringComparison.OrdinalIgnoreCase))!["handle"]!;
        var step = (await live.Run(Fixture("followers_seed"), null, Set("294", "DimBlockId", other)))["steps"]![0]!;
        Assert.Equal("NotApplicable", (string?)step["error_code"]);
    }

    [Theory]
    [InlineData("94", "UpperRightCorner", "2,2", "1,1")]
    [InlineData("283", "TextPosition", "5,5,0", "6,6,0")]
    public async Task A_value_that_a_later_step_changes_is_not(string handle, string property, string value, string later) =>
        Assert.Empty(Warnings(await live.Did(Fixture("associations_seed"), live.New("속성"), Set(handle, property, value), Set(handle, property, later))));

    [Theory]
    [InlineData("2CE", "Dimscale", "0", "AutoCAD left Dimscale of 2CE at 1.000000")]
    [InlineData("2DC", "Height", "0.891667", "AutoCAD left Height of 2DC at 1.533333")]
    public async Task A_value_that_AutoCAD_puts_back_when_the_object_closes_is_refused(string handle, string property, string value, string error)
    {
        var step = (await live.Run(Fixture("every_kind"), null, Set(handle, property, value)))["steps"]![0]!;
        Assert.Equal(("PROPERTY_NOT_KEPT", error), ((string?)step["error_code"], (string?)step["error"]));
    }

    [Fact]
    public async Task A_drawing_that_AutoCAD_cannot_read_back_whole_is_not_saved()
    {
        var saved = Path.Combine(Directory.CreateDirectory(live.New("나선") + ".d").FullName, "a.dwg");
        var body = await live.Run(Fixture("every_kind"), saved, Set("2EF", "Turns", "0"));
        Assert.Equal(("SAVE_NOT_VERIFIED", "the saved drawing reads back differently: 4 blocks and 43 entities, not 4 and 44; AutoCAD could not read 2EF"), ((string?)body["error_code"], (string?)body["error"]));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(saved)!));
    }

    async Task<(string[] Kept, string[] Lost)> Check(string drawing, string kind, string handle, Dictionary<string, Property> had)
    {
        var asked = had.Values.Select(p => (p.Name, Value: Other(p)!)).Where(a => a.Value is not null).ToList();
        string[] open = [.. asked.Where(a => a.Value == Unsettled).Select(a => a.Name)];
        asked.RemoveAll(a => a.Value == Unsettled);
        if (open.Length > 0)
            foreach (var (name, step) in open.Zip((await live.Run(drawing, null, [.. open.Select(n => Set(handle, n, "no such choice"))]))["steps"]!.AsArray()))
                asked.AddRange(Choice().Matches((string?)step!["error"] ?? "").Select(m => (name, m.Groups[1].Value)).Where(c => c.Value != had[name].Value));
        if (asked.Count == 0) return ([], []);
        var saved = live.New(kind);
        var body = await live.Run(new Order(drawing, [.. asked.Select(a => Set(handle, a.Name, a.Value)), Look(handle)], saved) { CarryOn = true });
        var steps = body["steps"]!.AsArray();
        string[] done = [.. asked.Zip(steps, (a, s) => (a.Name, Ok: (string?)s!["status"] == "ok")).Where(d => d.Ok).Select(d => d.Name).Distinct()];
        if (done.Length == 0) return ([], []);
        var (meant, found) = (Table(steps[^1]), Table((await live.Run(saved, null, Look(handle)))["steps"]![0]));
        string? Now(string n) => found.GetValueOrDefault(n)?.Value;
        return ([.. done.Where(n => Now(n) == meant[n].Value).Select(n => $"{kind}.{n}")], [.. done.Where(n => Now(n) != meant[n].Value).Select(n => $"{kind}.{n}: {meant[n].Value} was saved as {Now(n)}"), .. Warnings(body).Select(w => $"{kind}: {w}")]);
    }
}
