using System.Text.Json.Nodes;
using AutocadMcp.Host;

namespace AutocadMcp.Tests;

[Trait("needs", "autocad")]
public sealed class DimensionTiesTests(LiveEngine live) : IClassFixture<LiveEngine>
{
    const string Line = "27B", Dimension = "29F", Leader = "327";

    static Step Move(string handle, double x, double y) => new("modify.entity.transform", new JsonObject { ["handle"] = handle, ["translate"] = new JsonArray(x, y, 0) });
    static Step Turn(string handle, double angle, double x, double y) => new("modify.entity.transform", new JsonObject { ["handle"] = handle, ["rotate"] = angle, ["pivot"] = new JsonArray(x, y, 0) });

    static (double, double) At(JsonNode? point) => (Math.Round((double)point![0]!, 3), Math.Round((double)point[1]!, 3));

    async Task<(bool Tied, (double, double) First, (double, double) Last)> After(string seed, string handle, params Step[] steps)
    {
        var saved = live.New("치수");
        var body = await live.Did(Repository.At("tests", "fixtures", seed), saved, steps);
        var one = (await live.Entities(saved)).Single(e => (string)e["handle"]! == handle);
        Assert.Equal(one["extension_dictionary_handle"] is null ? $"""["{handle}"]""" : null, body["associations_lost"]?.ToJsonString());
        return one["vertices"] is JsonArray vertices
            ? (one["extension_dictionary_handle"] is not null, At(vertices[0] as JsonArray ?? vertices[0]!["point"]), At(vertices[^1] as JsonArray ?? vertices[^1]!["point"]))
            : (one["extension_dictionary_handle"] is not null, At(one["xline1_point"]), At(one["xline2_point"]));
    }

    [Fact]
    public async Task A_dimension_that_moves_alone_stays_where_it_was_put_and_lets_go_of_its_line() =>
        Assert.Equal((false, (31, 1), (41, 1)), await After("associations_seed.dwg", Dimension, Move(Dimension, 1, 1)));

    [Fact]
    public async Task A_dimension_that_moves_by_its_own_length_lets_go_though_a_point_lands_on_the_line() =>
        Assert.Equal((false, (40, 0), (50, 0)), await After("associations_seed.dwg", Dimension, Move(Dimension, 10, 0)));

    [Fact]
    public async Task A_dimension_whose_line_is_erased_stays_and_says_that_it_let_go() =>
        Assert.Equal((false, (30, 0), (40, 0)), await After("associations_seed.dwg", Dimension, new Step("modify.entity.erase", new JsonObject { ["handle"] = Line })));

    [Fact]
    public async Task A_dimension_that_turns_about_one_of_its_points_stays_turned_and_tied() =>
        Assert.Equal((true, (30, 0), (38.776, 4.794)), await After("associations_seed.dwg", Dimension, Turn(Dimension, .5, 30, 0)));

    [Fact]
    public async Task A_dimension_follows_its_line_whether_it_was_moved_itself_or_not()
    {
        Assert.Equal((true, (33, 4), (43, 4)), await After("associations_seed.dwg", Dimension, Move(Line, 3, 4)));
        Assert.Equal((true, (33, 4), (43, 4)), await After("associations_seed.dwg", Dimension, Move(Dimension, 0, 2), Move(Line, 3, 4)));
    }

    [Fact]
    public async Task A_leader_that_moves_alone_stays_where_it_was_put_and_lets_go() =>
        Assert.Equal((false, (131, 32), (136, 37)), await After("followers_seed.dwg", Leader, Move(Leader, 1, 2)));
}
