using System.Text.Json.Nodes;
using AutocadMcp.Host;

namespace AutocadMcp.Tests;

public sealed class RegistrySyncTests : IDisposable
{
    const string Args = """{"type":"object","properties":{}}""";
    readonly ShimHome box = new();

    public void Dispose() => box.Dispose();

    sealed class Describing(string[] operations) : IEngine
    {
        public Task<Answer> Run(Order order, CancellationToken stop)
        {
            Assert.Equal((null, "inspect.engine.operations"), (order.Drawing, Assert.Single(order.Steps).Operation));
            return Task.FromResult(new Answer(JsonNode.Parse($$$"""{"status":"ok","steps":[{"status":"ok","result":{"operations":[{{{string.Join(",", operations)}}}]}}]}""")!.AsObject(), "c", 1));
        }

        public Task<Played> Play(Script script, CancellationToken stop) => throw new InvalidOperationException();
    }

    static string Made(string id, bool writes = false, string needs = "database", string summary = "") =>
        $$"""{"id":"{{id}}","summary":"{{summary}}","writes":{{(writes ? "true" : "false")}},"needs":"{{needs}}","args":{{Args}}}""";

    async Task<JsonObject> Sync(bool check, params string[] operations)
    {
        var envelope = await Server.Envelope("cad.registry_sync", new() { ["check"] = check }, new Services(new Home(box.Root), new Describing(operations)), TestContext.Current.CancellationToken);
        return (JsonObject)envelope["result"]!;
    }

    JsonObject Row(string id) => Operations.Load(Path.Combine(box.Root, "config", "operations.json")).Find(id)!.Record;

    [Fact]
    public async Task A_new_operation_gets_a_row_beside_its_nearest_kin()
    {
        var answer = await Sync(false, Made("inspect.layers"), Made("modify.move", true), Made("modify.erase", true, summary: "Erase."));
        Assert.Equal("""["modify.erase"]""", answer["added"]!.ToJsonString());
        Assert.Equal("""{"id":"modify.erase","family":"modify","status":"implemented","summary":"Erase.","write_mode":"write_copy","args":""" + Args + "}", Row("modify.erase").ToJsonString());
    }

    [Fact]
    public async Task What_people_decided_stays_and_what_the_engine_knows_is_replaced()
    {
        await Sync(false, Made("inspect.layers"), Made("modify.move", true, "document", "Move it."), Made("live.zoom", needs: "window"));
        Assert.Equal("""{"id":"modify.move","family":"modify","status":"implemented","summary":"Move it.","write_mode":"write_copy","also":["write_original","live_edit"],"needs":"document","args":""" + Args + "}", Row("modify.move").ToJsonString());
        Assert.Equal("""{"id":"live.zoom","family":"live","status":"implemented","summary":"Zoom.","write_mode":"read","needs":"window","args":""" + Args + "}", Row("live.zoom").ToJsonString());
        Assert.Equal("cad.query_entities", (string?)Row("query.entities")["tool"]);
    }

    [Fact]
    public async Task A_second_run_changes_nothing()
    {
        string[] made = [Made("inspect.layers"), Made("modify.move", true)];
        Assert.Equal("ok", (string?)(await Sync(false, made))["status"]);
        var file = Path.Combine(box.Root, "config", "operations.json");
        var before = File.ReadAllBytes(file);
        var again = await Sync(true, made);
        Assert.Equal(("ok", 0, 0), ((string?)again["status"], again["added"]!.AsArray().Count, again["changed"]!.AsArray().Count));
        Assert.Equal(before, File.ReadAllBytes(file));
    }

    [Fact]
    public async Task A_check_writes_nothing_and_fails_when_something_differs()
    {
        var file = Path.Combine(box.Root, "config", "operations.json");
        var before = File.ReadAllBytes(file);
        var answer = await Sync(true, Made("inspect.layers"), Made("modify.move", true));
        Assert.Equal("error", (string?)answer["status"]);
        Assert.Equal("""["inspect.layers","modify.move"]""", answer["changed"]!.ToJsonString());
        Assert.Equal(before, File.ReadAllBytes(file));
    }

    [Fact]
    public async Task An_operation_done_by_a_script_is_not_missing()
    {
        box.Registry("""{"id":"run.batch","family":"run","status":"implemented","summary":"Many drawings.","write_mode":"read","script":"lab/batch.py"}""");
        Assert.Equal("ok", (string?)(await Sync(false))["status"]);
        Assert.Equal("lab/batch.py", Operations.Load(Path.Combine(box.Root, "config", "operations.json")).Find("run.batch")!.Script);
    }

    [Fact]
    public async Task An_operation_the_engine_lost_is_an_error()
    {
        var answer = await Sync(false, Made("inspect.layers"));
        Assert.Equal(("error", """["modify.move"]"""), ((string?)answer["status"], answer["missing"]!.ToJsonString()));
    }
}
