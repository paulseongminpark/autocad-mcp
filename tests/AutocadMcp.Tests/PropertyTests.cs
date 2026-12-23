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
        var drawing = Repository.At("tests", "fixtures", name + ".dwg");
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
        var steps = (await live.Run(new Order(drawing, [.. asked.Select(a => Set(handle, a.Name, a.Value)), Look(handle)], saved) { CarryOn = true }))["steps"]!.AsArray();
        string[] done = [.. asked.Zip(steps, (a, s) => (a.Name, Ok: (string?)s!["status"] == "ok")).Where(d => d.Ok).Select(d => d.Name).Distinct()];
        if (done.Length == 0) return ([], []);
        var (meant, found) = (Table(steps[^1]), Table((await live.Run(saved, null, Look(handle)))["steps"]![0]));
        string? Now(string n) => found.GetValueOrDefault(n)?.Value;
        return ([.. done.Where(n => Now(n) == meant[n].Value).Select(n => $"{kind}.{n}")], [.. done.Where(n => Now(n) != meant[n].Value).Select(n => $"{kind}.{n}: {meant[n].Value} was saved as {Now(n)}")]);
    }
}
