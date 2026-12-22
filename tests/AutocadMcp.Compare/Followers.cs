using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AutocadMcp.Compare;

static class Followers
{
    const string Linked = "associations_seed.dwg", Led = "followers_seed.dwg", Operation = "modify.entity.transform";

    static readonly string[] Geometry = ["0", "1", "8", "10", "11", "12", "13", "14", "15", "16", "40", "41", "42", "50", "51", "52", "53", "70", "71", "91", "97"];

    static readonly (string Seed, string Name, JsonObject[] Steps)[] Cases =
    [
        Of(Linked, "constrained_move", Move("279", 0, 5)), Of(Linked, "constrained_turn", Turn("27A", .5, 10, 0)), Of(Linked, "dimension_move", Move("27B", 3, 4)),
        Of(Linked, "dimension_scale", Grow("27B", 2, 30, 0)), Of(Linked, "radius_scale", Grow("27C", 2, 50, 0)), Of(Linked, "hatch_polyline", Move("27D", 0, 20)),
        Of(Linked, "hatch_circle", Grow("27E", 1.5, 80, 4)), Of(Linked, "path_turn", Turn("280", .5, 30, 30)), Of(Linked, "path_scale", Grow("280", 2, 30, 30)),
        Of(Linked, "center_mark_move", Move("282", 5, 5)), Of(Linked, "center_mark_scale", Grow("282", 2, 80, 30)), Of(Linked, "array_move", Move("2DC", 1, 2)),
        Of(Led, "hatch_opened", Move("279", 0, -2)), Of(Led, "hatch_slid", Move("279", 3, 0)), Of(Led, "island_inner", Move("286", 2, 1)),
        Of(Led, "island_outer", Grow("285", 1.2, 30, 7)), Of(Led, "island_across", Move("286", 12, 0)), Of(Led, "island_away", Move("286", 40, 0)),
        Of(Led, "solid_turn", Turn("28E", .4, 55, 4)), Of(Led, "ellipse_turn", Turn("290", .5, 80, 5)), Of(Led, "angular", Turn("292", .3, 0, 30)),
        Of(Led, "intersection", Turn("2B0", .2, 20, 30)), Of(Led, "intersection_gone", Move("2B0", 0, 40)), Of(Led, "arc_length", Grow("2CD", 1.5, 50, 35)),
        Of(Led, "ordinate", Move("2EC", 1, 2)), Of(Led, "insert", Move("305", 1, 2)), Of(Led, "mleader", Move("306", 1, 2)),
        Of(Led, "leader_text", Move("328", 1, 2)), Of(Led, "leader_line", Move("326", 1, 2)), Of(Led, "shared_line", Move("32B", 2, 3)),
        Of(Led, "dimension_and_hatch", Turn("364", .3, 25, 64)), Of(Led, "island_text", Move("380", 2, 1)), Of(Led, "text_outer", Grow("381", 1.1, 50, 65)),
        Of(Led, "viewport_clip", Move("3C1", -1, .5)), Of(Led, "two_steps", Move("364", 5, 0), Turn("364", .3, 30, 64))
    ];

    static (string, string, JsonObject[]) Of(string seed, string name, params JsonObject[] steps) => (seed, name, steps);
    static JsonObject Move(string handle, double x, double y) => new() { ["handle"] = handle, ["translate"] = new JsonArray(x, y, 0) };
    static JsonObject Turn(string handle, double angle, double x, double y) => new() { ["handle"] = handle, ["rotate"] = angle, ["pivot"] = new JsonArray(x, y, 0) };
    static JsonObject Grow(string handle, double scale, double x, double y) => new() { ["handle"] = handle, ["scale"] = scale, ["pivot"] = new JsonArray(x, y, 0) };
    static JsonObject Step(JsonObject args) => new() { ["operation"] = Operation, ["args"] = args.DeepClone() };

    public static async Task<int> Run(Runner runner, string engine)
    {
        var side = runner.Side("followers", engine);
        var folders = Cases.Select(c => Directory.CreateDirectory($"{side.Folder}/{c.Name}").FullName.Replace('\\', '/')).ToArray();

        await Task.WhenAll(Cases.Zip(folders, (one, folder) =>
        {
            var lines = one.Steps.Index().SelectMany(step =>
            {
                File.WriteAllText($"{folder}/{step.Index}.job.json", Step(step.Item).ToJsonString());
                return new[] { $"(setq AUTOCAD_MCP_JOB_IN \"{folder}/{step.Index}.job.json\" AUTOCAD_MCP_JOB_OUT \"{folder}/{step.Index}.result.json\")", "AUTOCAD_MCP_JOB" };
            }).Append($"(command \"_.SAVEAS\" \"2018\" \"{folder}/document.dwg\")");
            return runner.Play(side, $"followers document {one.Name}", Case.Fixture(runner.Root, one.Seed), runner.Loading(side, lines), TimeSpan.FromSeconds(150));
        }));

        foreach (var (one, folder) in Cases.Zip(folders))
        {
            var order = new JsonObject { ["drawing"] = Case.Fixture(runner.Root, one.Seed), ["steps"] = new JsonArray([.. one.Steps.Select(Step)]), ["save_as"] = $"{folder}/beside.dwg" };
            File.WriteAllText($"{folder}/order.json", order.ToJsonString());
        }
        var blank = Case.Fixture(runner.Root, "blank");
        await runner.Play(side, "followers beside", blank, runner.Loading(side, [Runner.Listed($"{side.Folder}/beside.list", folders.Select(f => $"{f}|")), "COMPARE_CASES"]), TimeSpan.FromSeconds(300));
        var drawings = folders.SelectMany(f => new[] { $"{f}/document.dwg", $"{f}/beside.dwg" });
        await runner.Play(side, "followers look", blank, runner.Loading(side, [Runner.Listed($"{side.Folder}/look.list", drawings), "COMPARE_LOOK"]), TimeSpan.FromSeconds(300));

        var different = 0;
        foreach (var (one, folder) in Cases.Zip(folders))
        {
            var failed = one.Steps.Index().Select(step => $"{folder}/{step.Index}.result.json").Append($"{folder}/answer.json")
                .Select(path => File.Exists(path) ? File.ReadAllText(path).Trim() : $"no {path}")
                .Where(answer => !answer.StartsWith('{') || JsonElement.Parse(answer).GetProperty("status").GetString() != "ok").ToArray();
            var (document, beside) = (Seen($"{folder}/document.dwg"), Seen($"{folder}/beside.dwg"));
            var apart = document.Zip(beside).Where(pair => pair.First != pair.Second).ToArray();
            if (failed.Length == 0 && document.Length > 0 && document.Length == beside.Length && apart.Length == 0) continue;
            different++;
            Console.WriteLine($"DIFF {one.Name} ({document.Length} seen in the document, {beside.Length} beside)");
            foreach (var answer in failed.Take(3)) Console.WriteLine($"   {answer[..Math.Min(answer.Length, 300)]}");
            foreach (var (x, y) in apart.Take(3)) Console.WriteLine($"   document {x[..Math.Min(x.Length, 300)]}\n   beside   {y[..Math.Min(y.Length, 300)]}");
        }
        foreach (var death in runner.Deaths) Console.WriteLine($"DIED {death}");
        Console.WriteLine($"same {Cases.Length - different}  different {different}  of {Cases.Length}");
        return different > 0 || !runner.Deaths.IsEmpty ? 1 : 0;
    }

    static string[] Seen(string drawing) => !File.Exists($"{drawing}.look.json") ? []
        : [.. JsonElement.Parse(File.ReadAllText($"{drawing}.look.json")).EnumerateArray().Select(Line)];

    static string Line(JsonElement entity)
    {
        var groups = entity.GetProperty("dxf").EnumerateArray().Select(g => g.EnumerateObject().Single())
            .Where(g => Geometry.Contains(g.Name)).Select(g => (Code: g.Name, Value: Rounded(g.Value))).ToArray();
        var pad = entity.GetProperty("pad").GetString();
        return pad + string.Join(' ', groups.Any(g => g is ("0", "HATCH")) ? Boundary(groups) : groups.Select(g => $"({g.Code} {g.Value})"));
    }

    static IEnumerable<string> Boundary((string Code, string Value)[] groups)
    {
        var corners = groups.Where(g => g.Code == "10").Select(g => Point(g.Value)).ToHashSet();
        for (var i = 0; i + 3 < groups.Length; i++)
            if (groups.Skip(i).Take(4).Select(g => g.Code).SequenceEqual(["10", "40", "50", "51"]) && Math.Abs(Number(groups[i + 3].Value) - Number(groups[i + 2].Value) - Math.Tau) <= .001)
            {
                var (center, radius) = (Point(groups[i].Value), Number(groups[i + 1].Value));
                corners.Remove(center);
                corners.Add((center.X - radius, center.Y));
                corners.Add((center.X + radius, center.Y));
            }
        var ellipses = groups.Zip(groups.Skip(1)).Where(p => p.First.Code == "11" && p.Second.Code == "40").Select(p => $"(11 {p.First.Value}) (40 {p.Second.Value})");
        return groups.Where(g => g.Code is "71" or "91" or "97").Select(g => $"({g.Code} {g.Value})").Concat(ellipses)
            .Concat(corners.Order().Select(c => string.Create(CultureInfo.InvariantCulture, $"({c.X:F4},{c.Y:F4})")));
    }

    static double Number(string text) => double.Parse(text, CultureInfo.InvariantCulture);

    static (double X, double Y) Point(string text) => text.Split(',') is [var x, var y, ..] ? (Number(x), Number(y)) : default;

    static string Rounded(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Array => string.Join(',', value.EnumerateArray().Select(Rounded)),
        JsonValueKind.Number => value.GetDouble().ToString("F4", CultureInfo.InvariantCulture),
        _ => value.ToString()
    };
}
