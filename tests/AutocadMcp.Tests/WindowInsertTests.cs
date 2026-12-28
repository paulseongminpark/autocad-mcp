using System.Text.Json.Nodes;
using AutocadMcp.Host;
using AutocadMcp.Ir;

namespace AutocadMcp.Tests;

[Trait("needs", "autocad")]
public sealed class WindowInsertTests : ConsoleBench
{
    const string Mark = "@@", Tag = "AecDbMvBlockRef";
    const string Count = "(progn (setq n 0 b (tblnext \"BLOCK\" T)) (while b (setq n (1+ n) b (tblnext \"BLOCK\"))) (princ (strcat \"\\n" + Mark + "\" (itoa (sslength (ssget \"_X\" (list (cons 410 \"Model\"))))) \" \" (itoa n) \"\\n\")) (princ))";

    [Theory]
    [InlineData("Floor Plan.dwg")]
    [InlineData("Furniture Plan.dwg")]
    [InlineData("Stairs Roof Plan.dwg")]
    public async Task An_architectural_plan_brought_into_a_window_goes_with_undo_and_comes_back_with_redo(string name)
    {
        const int rounds = 4;
        var counts = Counts(await InWindow(name, insert => [Count, .. Enumerable.Repeat((string[])[.. insert, Count, "_.U", "_.REDO", Count, "_.U", Count], rounds).SelectMany(round => round)]));
        var (before, brought) = (counts[0], counts[1]);
        Assert.NotEqual(before, brought);
        Assert.Equal([before, .. Enumerable.Repeat((string[])[brought, brought, before], rounds).SelectMany(round => round)], counts);
    }

    [Fact]
    public async Task The_tags_of_a_plan_in_inches_have_their_size_at_once_in_a_window_with_a_drawing_in_millimetres()
    {
        var (request, seen) = (Path.Combine(folder, "look.json"), Path.Combine(folder, "seen.json"));
        File.WriteAllText(request, """{"operation":"inspect.database.graph","args":{}}""");
        await InWindow("Floor Plan.dwg", insert => [.. insert, $"(setq AUTOCAD_MCP_JOB_IN \"{Slashed(request)}\" AUTOCAD_MCP_JOB_OUT \"{Slashed(seen)}\")", "AUTOCAD_MCP_JOB"]);
        var wanted = Sizes(await Parts(new Consoles(Here()), Plan("Floor Plan.dwg")));
        Assert.NotEmpty(wanted);
        Assert.Equal(wanted, Sizes(Parts(Json.ReadObject(seen)["result"]!)));
    }

    static (double, double)[] Sizes(IEnumerable<JsonNode> parts) =>
        [.. from part in parts
            where (string)part["dxf_name"]! == Tag && part["bbox"] is not null
            let box = part["bbox"]!.AsArray().Select(at => (double)at!).ToArray()
            select (Math.Round(box[3] - box[0], 6), Math.Round(box[4] - box[1], 6)) into size
            orderby size
            select size];

    static string[] Counts(string told) => [.. told.Split('\n').Where(line => line.StartsWith(Mark, StringComparison.Ordinal)).Select(line => line[Mark.Length..].Trim())];

    static string Plan(string name) => Path.Combine(Path.GetDirectoryName(Walls)!, name);

    static string Slashed(string path) => path.Replace('\\', '/');

    async Task<string> InWindow(string plan, Func<string[], IEnumerable<string>> with)
    {
        var home = Here();
        var (open, request, result) = (Path.Combine(folder, "open.dwg"), Path.Combine(folder, "insert.json"), Path.Combine(folder, "inserted.json"));
        FileCopy.ByReading(Fixture("native_sample.dwg"), open);
        File.WriteAllText(request, new JsonObject { ["operation"] = "transform.database.insert_block", ["args"] = new JsonObject { ["name"] = "plan", ["path"] = Plan(plan) } }.ToJsonString());
        var played = Task.FromResult<Played?>(null);
        var window = new FakeWindow
        {
            Version = home.Autocad.At.Release.ToString(),
            Does = commands => played = Play([.. with(commands.TrimEnd('\n').Split('\n'))])
        };
        await new WindowEngine(home, window).Edit(request, result, TimeSpan.FromMinutes(2), Stop);
        var told = (await played)!;
        Assert.Equal((0, "ok"), (told.ExitCode, (string?)Json.ReadObject(result)["status"]));
        return told.Output;

        async Task<Played?> Play(string[] lines) => await new Consoles(home).Play(new Script(open, lines) { Writes = true }, Stop);
    }
}
