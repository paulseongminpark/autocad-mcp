using System.Text.Json.Nodes;
using AutocadMcp.Host;

namespace AutocadMcp.Tests;

sealed class ShimHome : IDisposable
{
    public string Root { get; } = Directory.CreateTempSubdirectory("shim-홈-").FullName;

    public ShimHome() => Registry(
        """{"id":"inspect.layers","family":"inspect","status":"implemented","summary":"Layers.","write_mode":"read"}""",
        """{"id":"modify.move","family":"modify","status":"implemented","summary":"Move.","write_mode":"write_copy","also":["write_original","live_edit"],"args":{"required":["handle"]}}""",
        """{"id":"live.zoom","family":"live","status":"blocked","summary":"Zoom.","reason":"needs a window","write_mode":"read","needs":"window"}""",
        """{"id":"query.entities","family":"query","status":"implemented","summary":"Query.","write_mode":"read","tool":"cad.query_entities"}""");

    public void Registry(params string[] operations) =>
        Write("config/operations.json", $$"""{"schema":"autocad_mcp.operations.v3","operations":[{{string.Join(",", operations)}}]}""");

    public void Write(string path, string text)
    {
        var full = Path.Combine(Root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    public async Task<JsonObject> Call(string tool, JsonObject? args = null, Home? home = null)
    {
        var envelope = await Server.Envelope(tool, args ?? [], new Services(home ?? new Home(Root), new NoEngine()), TestContext.Current.CancellationToken);
        Assert.True((bool)envelope["ok"]!, envelope.ToJsonString());
        return (JsonObject)envelope["result"]!;
    }

    public async Task<string> Refused(string tool, JsonObject args)
    {
        var envelope = await Server.Envelope(tool, args, new Services(new Home(Root), new NoEngine()), TestContext.Current.CancellationToken);
        Assert.False((bool)envelope["ok"]!, envelope.ToJsonString());
        return (string)envelope["error"]!;
    }

    public async Task<(int Exit, JsonObject Answer)> Command(string command, JsonObject args)
    {
        Write("args.json", args.ToJsonString());
        using var output = new StringWriter();
        using var errors = new StringWriter();
        var exit = await CommandLine.Run([.. command.Split(' '), "@" + Path.Combine(Root, "args.json")],
            new Services(new Home(Root), new NoEngine()), output, errors, TestContext.Current.CancellationToken);
        return (exit, (JsonObject)JsonNode.Parse(output.ToString())!);
    }

    public void Dispose() => Directory.Delete(Root, true);

    sealed class NoEngine : IEngine
    {
        public Task<Answer> Run(Order order, CancellationToken stop) => throw new InvalidOperationException("no engine in this test");
        public Task<Played> Play(Script script, CancellationToken stop) => throw new InvalidOperationException("no engine in this test");
    }
}
