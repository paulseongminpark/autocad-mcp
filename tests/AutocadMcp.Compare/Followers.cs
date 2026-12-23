using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AutocadMcp.Compare;

static class Followers
{
    const string Linked = "associations_seed.dwg", Led = "followers_seed.dwg", Filled = "hatches_seed.dwg", Beside = "beside", Held = "held";

    static readonly string[] Ways = [Beside, Held];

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
        Of(Led, "viewport_clip", Move("3C1", -1, .5)), Of(Led, "two_steps", Move("364", 5, 0), Turn("364", .3, 30, 64)),
        Of(Linked, "dimension_source_erased", Erase("27B")), Of(Linked, "hatch_source_erased", Erase("27D")), Of(Led, "leader_source_erased", Erase("326")), Of(Led, "shared_line_erased", Erase("32B")),
        Of(Linked, "dimension_alone", Move("29F", 1, 1)), Of(Linked, "line_and_dimension", Move("27B", 3, 4), Move("29F", 3, 4)), Of(Linked, "dimension_and_line", Move("29F", 3, 4), Move("27B", 3, 4)),
        Of(Linked, "line_and_dimension_apart", Move("27B", 3, 4), Move("29F", 0, 2)), Of(Linked, "line_twice", Move("27B", 3, 4), Turn("27B", .5, 33, 4)), Of(Linked, "circle_and_radius", Grow("27C", 2, 50, 0), Move("2BA", 1, 1)),
        Of(Linked, "constrained_both", Move("279", 0, 5), Move("27A", 2, 0)), Of(Linked, "constrained_twice", Move("279", 0, 5), Turn("279", .5, 0, 5)), Of(Linked, "constrained_and_dimension", Move("279", 0, 5), Move("283", 0, -1)),
        Of(Linked, "path_twice", Turn("280", .5, 30, 30), Grow("280", 2, 30, 30)), Of(Linked, "center_mark_twice", Move("282", 5, 5), Grow("282", 2, 85, 35)),
        Of(Linked, "dimension_colored", Color("29F")), Of(Linked, "dimension_text_moved", Put("29F", "TextPosition", 36, -3)), Of(Linked, "dimension_line_moved", Put("29F", "DimLinePoint", 40, -7)), Of(Linked, "dimension_point_moved", Put("29F", "XLine1Point", 32, 1)),
        Of(Linked, "dimension_turned", Turn("29F", .5, 30, 0)), Of(Linked, "dimension_turned_at_its_second_point", Turn("29F", .5, 40, 0)), Of(Linked, "dimension_turned_in_the_middle", Turn("29F", .5, 35, 0)), Of(Linked, "dimension_second_point_moved", Put("29F", "XLine2Point", 41, 1)),
        Of(Linked, "dimension_slid_along", Move("29F", 10, 0)), Of(Linked, "dimension_moved_and_back", Move("29F", 1, 1), Move("29F", -1, -1)), Of(Linked, "dimension_line_moved_with_line", Move("27B", 3, 4), Put("29F", "DimLinePoint", 40, -7)), Of(Linked, "radius_alone", Move("2BA", 1, 1)),
        Of(Led, "dimension_and_one_of_two", Move("2B2", 1, 2), Move("2B3", 1, 2)), Of(Led, "dimension_and_two_of_three", Move("2B0", 1, 2), Move("2B2", 1, 2), Move("2B3", 1, 2)), Of(Led, "dimension_and_three_of_three", Move("2B0", 1, 2), Move("2B1", 1, 2), Move("2B2", 1, 2), Move("2B3", 1, 2)),
        Of(Led, "angular_and_one_line", Move("292", 1, 2), Move("294", 1, 2)), Of(Led, "angular_alone", Move("294", 1, 2)), Of(Led, "arc_length_alone", Move("2CE", 1, 2)), Of(Led, "ordinate_alone", Move("2ED", 1, 2)),
        Of(Linked, "center_mark_alone", Move("314", 2, 3)), Of(Linked, "array_alone", Move("2F9", 2, 3)), Of(Linked, "array_turned", Turn("2F9", .5, 0, 0)), Of(Linked, "array_with_its_source", Move("2DC", 2, 3), Move("2F9", 2, 3)), Of(Linked, "circle_and_center_mark", Move("282", 5, 5), Move("314", 5, 5)),
        Of(Led, "viewport_alone", Move("3C3", 1, 1)), Of(Led, "viewport_and_clip", Move("3C1", -1, .5), Move("3C3", -1, .5)),
        Of(Led, "leader_colored", Color("327")), Of(Led, "mleader_alone", Move("321", 1, 2)), Of(Led, "leader_text_alone", Move("328", 3, 3)),
        Of(Led, "leader_alone", Move("327", 1, 2)), Of(Led, "leader_and_line", Move("327", 1, 2), Move("326", 1, 2)), Of(Led, "leader_line_and_text", Move("326", 1, 2), Move("328", 1, 2)),
        Of(Led, "leader_with_all", Move("326", 1, 2), Move("327", 1, 2), Move("328", 1, 2)), Of(Led, "mleader_and_line", Move("306", 1, 2), Move("321", 1, 2)), Of(Led, "angular_both", Turn("292", .3, 0, 30), Turn("293", .3, 0, 30)),
        Of(Led, "insert_and_dimension", Move("305", 1, 2), Move("307", 1, 2)), Of(Led, "shared_line_and_dimension", Move("32B", 2, 3), Move("32C", 2, 3)), Of(Led, "dimension_and_hatch_with_all", Move("364", 5, 0), Move("365", 5, 0), Move("37F", 5, 0)),
        Of(Filled, "crossing_in", Move("2DB", -4, 0)), Of(Filled, "crossing_turned", Turn("2DA", .2, 0, 0)), Of(Filled, "crossing_opened", Move("2DB", 40, 0)), Of(Filled, "crossing_erased", Erase("2DB")),
        Of(Filled, "circle_line_up", Move("2E8", 0, 1)), Of(Filled, "circle_smaller", Grow("2E7", .8, 25, 5)), Of(Filled, "circle_gone", Move("2E7", 0, 40)),
        Of(Filled, "ellipse_line_up", Move("2EE", 0, 0.5)), Of(Filled, "ellipse_down", Move("2ED", 0, -1)), Of(Filled, "round_island_inside", Move("308", 1, 1)),
        Of(Filled, "round_island_across", Move("308", 4, 0)), Of(Filled, "round_island_away", Move("308", 40, 0)), Of(Filled, "round_island_wall_in", Move("305", -1, 0)),
        Of(Filled, "round_island_erased", Erase("308")), Of(Filled, "text_inside", Move("315", 1, 1)), Of(Filled, "text_wall_in", Move("312", -1, 0)), Of(Filled, "text_away", Move("315", 0, 40)),
        Of(Filled, "spline_line_up", Move("31D", 0, 1)), Of(Filled, "spline_up", Move("31C", 0, 1)), Of(Filled, "nested_inner", Move("331", 1, 1)), Of(Filled, "nested_outer", Grow("330", 1.2, 125, 5)),
        Of(Filled, "nested_inner_away", Move("331", 40, 0)), Of(Filled, "chosen_grown", Grow("33C", 1.5, 145, 5)), Of(Filled, "chosen_moved", Move("33C", 0, 20)),
        Of(Filled, "arc_line_in", Move("340", 1, 0)), Of(Filled, "arc_moved", Move("33F", -1, 0)), Of(Filled, "polylines_up", Move("345", 0, 1)), Of(Filled, "polylines_moved", Move("346", 1, 1)),
        Of(Filled, "two_middle", Move("350", 1, 0)), Of(Filled, "two_edge", Move("34D", 1, 0)), Of(Filled, "two_top", Move("34E", 0, -2)), Of(Filled, "solid_in", Move("35C", -4, 0)),
        Of(Filled, "hatch_moved", Move("2E4", 3, 3)), Of(Filled, "chosen_hatch_moved", Move("33D", 3, 3)), Of(Filled, "hatch_and_line", Move("2E4", 3, 3), Move("2DB", -4, 0)),
        Of(Filled, "lines_and_hatch", Move("2DA", 1, 2), Move("2DB", 1, 2), Move("2DC", 1, 2), Move("2DD", 1, 2), Move("2E4", 1, 2)), Of(Filled, "polyline_and_hatch", Move("33C", 0, 20), Move("33D", 0, 20)),
        Of(Filled, "nudged_and_line", Move("2E4", .1, .1), Move("2DB", -4, 0)), Of(Filled, "hatch_and_two_lines", Move("2E4", 1, 0), Move("2DB", 1, 0), Move("2DD", 1, 0)),
        Of(Filled, "hatch_and_three_lines", Move("2E4", 1, 0), Move("2DA", 1, 0), Move("2DB", 1, 0), Move("2DD", 1, 0)), Of(Filled, "hatch_and_lines_apart", Move("2E4", 1, 0), Move("2DA", 1, 0), Move("2DB", 2, 0), Move("2DC", 1, 0), Move("2DD", 1, 0)),
        Of(Filled, "line_colored", Color("2DB")), Of(Filled, "moved_twice", Move("2DB", -4, 0), Move("2DC", 0, 1)),
        Of(Filled, "all_frozen", Layer("CROSSING", "frozen"), Move("2DB", -4, 0)), Of(Filled, "all_off", Layer("CROSSING", "off"), Move("2DB", -4, 0)),
        Of(Filled, "boundary_frozen", Onto("2E4", "0"), Layer("CROSSING", "frozen"), Move("2DB", -4, 0)), Of(Filled, "boundary_off", Onto("2E4", "0"), Layer("CROSSING", "off"), Move("2DB", -4, 0)),
        Of(Filled, "hatch_locked", Layer("AWAY", "locked"), Onto("2E4", "AWAY"), Move("2DB", -4, 0)), Of(Filled, "hatch_frozen", Layer("AWAY", "frozen"), Onto("2E4", "AWAY"), Move("2DB", -4, 0)),
        Of(Filled, "one_side_locked", Layer("AWAY", "locked"), Onto("2DA", "AWAY"), Move("2DB", -4, 0)), Of(Filled, "one_side_frozen", Layer("AWAY", "frozen"), Onto("2DA", "AWAY"), Move("2DB", -4, 0)),
        Of(Filled, "hatch_locked_opened", Layer("AWAY", "locked"), Onto("2E4", "AWAY"), Move("2DB", 40, 0)), Of(Filled, "one_side_locked_opened", Layer("AWAY", "locked"), Onto("2DA", "AWAY"), Move("2DB", 40, 0)),
        Of(Filled, "one_side_locked_erased", Layer("AWAY", "locked"), Onto("2DA", "AWAY"), Erase("2DB")), Of(Filled, "island_frozen", Layer("AWAY", "frozen"), Onto("308", "AWAY"), Move("308", 1, 1))
    ];

    static (string, string, JsonObject[]) Of(string seed, string name, params JsonObject[] steps) => (seed, name, steps);
    static JsonObject Move(string handle, double x, double y) => Transform(new() { ["handle"] = handle, ["translate"] = new JsonArray(x, y, 0) });
    static JsonObject Turn(string handle, double angle, double x, double y) => Transform(new() { ["handle"] = handle, ["rotate"] = angle, ["pivot"] = new JsonArray(x, y, 0) });
    static JsonObject Grow(string handle, double scale, double x, double y) => Transform(new() { ["handle"] = handle, ["scale"] = scale, ["pivot"] = new JsonArray(x, y, 0) });
    static JsonObject Layer(string name, string state) => Step("write.layer.create", new() { ["name"] = name, [state] = true });
    static JsonObject Onto(string handle, string layer) => Step("modify.entity.common", new() { ["handle"] = handle, ["set_layer"] = layer });
    static JsonObject Color(string handle) => Step("modify.entity.common", new() { ["handle"] = handle, ["set_color_index"] = 1 });
    static JsonObject Put(string handle, string property, double x, double y) => Step("automate.property.set", new() { ["handle"] = handle, ["property"] = property, ["value"] = string.Create(CultureInfo.InvariantCulture, $"{x},{y},0") });
    static JsonObject Erase(string handle) => Step("modify.entity.erase", new() { ["handle"] = handle });
    static JsonObject Transform(JsonObject args) => Step("modify.entity.transform", args);
    static JsonObject Step(string operation, JsonObject args) => new() { ["operation"] = operation, ["args"] = args };

    public static async Task<int> Run(Runner runner, string engine)
    {
        var side = runner.Side("followers", engine);
        var folders = Cases.Select(c => Directory.CreateDirectory($"{side.Folder}/{c.Name}").FullName.Replace('\\', '/')).ToArray();

        await Task.WhenAll(Cases.Zip(folders, (one, folder) =>
        {
            var jobs = one.Steps.Index().Select(step =>
            {
                File.WriteAllText($"{folder}/{step.Index}.job.json", step.Item.ToJsonString());
                return $"{folder}/{step.Index}.job.json|{folder}/{step.Index}.result.json";
            }).ToArray();
            string[] lines = [Runner.Listed($"{folder}/steps.list", jobs), "COMPARE_STEPS", $"(command \"_.SAVEAS\" \"2018\" \"{folder}/document.dwg\")"];
            return runner.Play(side, $"followers document {one.Name}", Case.Fixture(runner.Root, one.Seed), runner.Loading(side, lines), TimeSpan.FromSeconds(150));
        }));

        foreach (var (one, folder) in Cases.Zip(folders))
            foreach (var way in Ways)
            {
                var order = new JsonObject { ["steps"] = new JsonArray([.. one.Steps.Select(s => s.DeepClone())]), ["save_as"] = $"{folder}/{way}.dwg" };
                if (way == Beside) order["drawing"] = Case.Fixture(runner.Root, one.Seed);
                File.WriteAllText($"{Directory.CreateDirectory($"{folder}/{way}").FullName}/order.json", order.ToJsonString());
            }
        await Task.WhenAll(Cases.Zip(folders, (one, folder) => runner.Play(side, $"followers held {one.Name}", Case.Fixture(runner.Root, one.Seed),
            runner.Loading(side, [Runner.Listed($"{folder}/held.list", [$"{folder}/{Held}|"]), "COMPARE_CASES"]), TimeSpan.FromSeconds(150))));
        var blank = Case.Fixture(runner.Root, "blank");
        await runner.Play(side, "followers beside", blank, runner.Loading(side, [Runner.Listed($"{side.Folder}/beside.list", folders.Select(f => $"{f}/{Beside}|")), "COMPARE_CASES"]), TimeSpan.FromSeconds(300));
        var drawings = folders.SelectMany(f => Ways.Prepend("document").Select(way => $"{f}/{way}.dwg"));
        await runner.Play(side, "followers look", blank, runner.Loading(side, [Runner.Listed($"{side.Folder}/look.list", drawings), "COMPARE_LOOK"]), TimeSpan.FromSeconds(300));

        var different = 0;
        foreach (var (one, folder) in Cases.Zip(folders))
        {
            var document = Seen($"{folder}/document.dwg");
            var failed = one.Steps.Index().Select(step => $"{folder}/{step.Index}.result.json").Concat(Ways.Select(way => $"{folder}/{way}/answer.json"))
                .Select(path => File.Exists(path) ? File.ReadAllText(path).Trim() : $"no {path}")
                .Where(answer => !answer.StartsWith('{') || JsonElement.Parse(answer).GetProperty("status").GetString() != "ok")
                .Select(answer => $"   {answer[..Math.Min(answer.Length, 300)]}");
            var apart = Ways.Select(way => (Way: way, Seen: Seen($"{folder}/{way}.dwg"))).SelectMany(other => document.Length == 0 || document.Length != other.Seen.Length
                ? [$"   {document.Length} seen in the document, {other.Seen.Length} {other.Way}"]
                : document.Zip(other.Seen).Where(pair => pair.First != pair.Second).Take(3).Select(pair => $"   document {pair.First[..Math.Min(pair.First.Length, 300)]}\n   {other.Way} {pair.Second[..Math.Min(pair.Second.Length, 300)]}"));
            string[] said = [.. failed, .. apart];
            if (said.Length == 0) continue;
            different++;
            Console.WriteLine($"DIFF {one.Name}\n{string.Join('\n', said.Take(8))}");
        }
        foreach (var death in runner.Deaths) Console.WriteLine($"DIED {death}");
        var early = Runner.ClosedTooEarly(side, folders.SelectMany(folder => Ways.Select(way => $"{folder}/{way}")));
        Console.WriteLine($"same {Cases.Length - different}  different {different}  of {Cases.Length}");
        return different + early > 0 || !runner.Deaths.IsEmpty ? 1 : 0;
    }

    static string[] Seen(string drawing) => !File.Exists($"{drawing}.look.json") ? []
        : [.. JsonElement.Parse(File.ReadAllText($"{drawing}.look.json")).EnumerateArray().Select(Line)];

    static string Line(JsonElement entity)
    {
        var pad = entity.GetProperty("pad").GetString()!;
        var inside = string.IsNullOrWhiteSpace(pad);
        return pad + string.Join(' ', entity.GetProperty("dxf").EnumerateArray().Select(g => g.EnumerateObject().Single()).Where(g => !inside || g.Name != "5").Select(g => $"({g.Name} {Rounded(g.Value)})"));
    }

    static string Rounded(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Array => string.Join(',', value.EnumerateArray().Select(Rounded)),
        JsonValueKind.Number => value.GetDouble().ToString("F4", CultureInfo.InvariantCulture),
        _ => value.ToString()
    };
}
