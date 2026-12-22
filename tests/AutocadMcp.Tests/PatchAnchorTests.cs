using System.Text;
using System.Text.Json.Nodes;
using AutocadMcp.Ir;

namespace AutocadMcp.Tests;

public class PatchAnchorTests
{
    const string App = "AUTOCAD_MCP_ANCHOR", OldApp = "ARIADNE_ANCHOR";

    static Task<JsonObject> Set(PatchBench bench, string handle = "7F", string body = """{"meaning":"외벽"}""", string author = "tester") =>
        bench.Call("cad.anchor_set", ("dwg", bench.Drawing), ("handle", handle), ("body", Json.Parse(body)), ("author_agent", author), ("tags", new JsonArray("wall")), ("out", bench.Out));

    static Task<JsonObject> Clear(PatchBench bench, string drawing) =>
        bench.Call("cad.anchor_clear", ("dwg", drawing), ("handle", "7F"), ("author_agent", "tester"), ("out", Path.Combine(bench.Root, "clear")));

    static PatchBench WithOldAnchor()
    {
        var bench = new PatchBench("7F");
        var drawing = Json.ReadObject(bench.Drawing);
        drawing["entities"]![0]!["xdata"] = new JsonObject { [OldApp] = new JsonArray("old"), ["OTHER"] = new JsonArray("kept") };
        File.WriteAllText(bench.Drawing, drawing.ToJsonString());
        return bench;
    }

    static string[] Apps(PatchBench bench, string? file = null) => [.. ((JsonObject)bench.Entities(file)[0]!["xdata"]!).Select(p => p.Key)];

    [Fact]
    public async Task An_anchor_replaces_the_one_under_the_old_name()
    {
        var bench = WithOldAnchor();
        var answer = await Set(bench);
        Assert.Equal(("ok", "7F", "anchor-set-7F"), ((string?)answer["status"], (string?)answer["handle"], (string?)answer["patch_result"]!["patch_id"]));
        Assert.Equal(["OTHER", App], Apps(bench));
        Assert.Single(bench.Engine.Orders, o => o.SaveAs is not null);
    }

    [Fact]
    public async Task An_anchor_holds_the_interpretation_in_pieces_with_a_checksum()
    {
        var bench = new PatchBench("7F");
        await Set(bench, body: $$"""{"meaning":"외벽","note":"{{new string('x', 400)}}"}""");
        var values = bench.Entities()[0]!["xdata"]![App]!.AsArray().Select(v => (string)v!["value"]!).ToArray();
        var payload = Convert.FromBase64String(string.Concat(values[1..]));
        Assert.Equal($"ANCHOR1|n={values.Length - 1}|len={payload.Length}|sha256={Digest.Of(payload)}", values[0]);
        Assert.All(values[1..], v => Assert.InRange(v.Length, 1, 250));
        var envelope = Json.ParseObject(Encoding.UTF8.GetString(payload));
        Assert.Equal(["author_agent", "body", "schema_version", "tags", "timestamp", "tombstone"], envelope.Select(p => p.Key));
        Assert.Equal(("tester", "외벽", "wall", false), ((string?)envelope["author_agent"], (string?)envelope["body"]!["meaning"], (string?)envelope["tags"]![0], (bool)envelope["tombstone"]!));
    }

    [Fact]
    public async Task Setting_the_same_anchor_again_changes_nothing()
    {
        var bench = new PatchBench("7F");
        await Set(bench);
        var drawing = File.ReadAllBytes(bench.Output);
        Assert.Equal("ok", (string?)(await Set(bench))["status"]);
        Assert.Equal(drawing, File.ReadAllBytes(bench.Output));
        Assert.Equal("blocked", (string?)(await Set(bench, body: """{"meaning":"문"}"""))["status"]);
    }

    [Fact]
    public async Task Clearing_removes_the_anchor_under_both_names()
    {
        var bench = WithOldAnchor();
        Assert.Equal("ok", (string?)(await Clear(bench, bench.Drawing))["status"]);
        Assert.Equal(["OTHER"], Apps(bench, Path.Combine(bench.Root, "clear", "staged_output.dwg")));
        Assert.Equal([OldApp, "OTHER"], Apps(bench, bench.Drawing));
    }

    [Fact]
    public async Task An_anchor_on_an_absent_entity_is_partial() => Assert.Equal("partial", (string?)(await Set(new PatchBench("7F"), "FFFF"))["status"]);

    [Theory]
    [InlineData("   ", 10, "author_agent is required and must be a non-empty string")]
    [InlineData("tester", 9000, "anchor payload is ")]
    public async Task An_anchor_that_cannot_be_written_is_blocked(string author, int size, string reason)
    {
        var bench = new PatchBench("7F");
        var answer = await Set(bench, body: $$"""{"note":"{{new string('x', size)}}"}""", author: author);
        Assert.Equal("blocked", (string?)answer["status"]);
        Assert.StartsWith(reason, (string?)answer["reason"]);
        Assert.False(Directory.Exists(bench.Out));
    }
}
