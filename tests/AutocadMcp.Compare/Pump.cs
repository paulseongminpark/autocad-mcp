using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AutocadMcp.Compare;

static class Pump
{
    const string LeftEarly = "CADAGENT_PUMP: Pipe is broken.";

    static string Ask(string operation, string args = "{}") => $"{{\"steps\":[{{\"operation\":\"{operation}\",\"args\":{args}}}]}}\n";

    static string Inspect(string handle) => Ask("live.inspect_entity", $"{{\"handle\":\"{handle}\"}}");

    static readonly (string Name, int Patience, bool Connects, bool Leaves, string[] Sends)[] Talks =
    [
        ("answers", 20, true, false, [
            Ask("live.echo", "{\"message\":\"평면도 \\\"1\\\"\"}"), Ask("live.status"), Ask("live.list_documents"), Ask("live.active_document"),
            Inspect("27A"), Inspect("27F"), Inspect("27D"), Inspect("2EE"), Inspect("289"), Inspect("280"), Inspect("10"), Inspect("FFFFF"), Ask("live.inspect_entity"),
            Ask("live.inspect_selection"), Ask("live.highlight_handles", "{\"handles\":[\"27A\"]}"), Ask("live.clear_highlight"), Ask("live.zoom_to_handles", "{\"handles\":[\"27A\"]}"),
            Ask("live.render_view"), Ask("live.unknown"), Ask("inspect.entity.grips", "{\"handle\":\"27B\"}"), "{\"stop\":true}\n"]),
        ("refusals", 20, true, true, [
            Ask("write.entity.line", "{\"start\":[0,0,0],\"end\":[1,1,0]}"), "{\"drawing\":\"C:/x.dwg\",\"steps\":[]}\n", "{\"save_as\":\"C:/x.dwg\",\"steps\":[]}\n",
            "{\"steps\":[{\"operation\":\"live.status\",\"answer\":\"C:/x.json\"}]}\n", Ask("live.status"), "not json\n", Ask("live.echo", "{\"message\":\"1\"}") + Ask("live.echo", "{\"message\":\"2\"}")]),
        ("nobody_connects", 3, false, false, []),
        ("silent_client", 3, true, false, []),
        ("request_too_long", 20, true, false, [new string('x', 2 << 20)])
    ];

    public static async Task<int> Run(Runner runner, string oldEngine, string newEngine, int show)
    {
        var (old, now) = (runner.Side("old", oldEngine), runner.Side("new", newEngine));
        var different = 0;
        foreach (var talk in Talks)
        {
            var changes = Diff.Between(await Said(runner, old, talk), await Said(runner, now, talk));
            if (changes.Count == 0) continue;
            different++;
            Diff.Print($"pump.{talk.Name}", changes, show);
        }
        foreach (var death in runner.Deaths) Console.WriteLine($"DIED {death}");
        Console.WriteLine($"same {Talks.Length - different}  different {different}  of {Talks.Length}");
        return different > 0 || !runner.Deaths.IsEmpty ? 1 : 0;
    }

    static async Task<JsonElement> Said(Runner runner, Side side, (string Name, int Patience, bool Connects, bool Leaves, string[] Sends) talk)
    {
        var pipe = $"compare_pump_{Environment.ProcessId}_{Path.GetFileName(side.Folder)}_{talk.Name}";
        Environment.SetEnvironmentVariable("AUTOCAD_MCP_PUMP_PIPE", pipe);
        Environment.SetEnvironmentVariable("AUTOCAD_MCP_PUMP_TIMEOUT", talk.Patience.ToString());
        var console = runner.Play(side, $"pump {talk.Name}", Case.Fixture(runner.Root, "every_kind.dwg"), runner.Loading(side, ["CADAGENT_STATUS", "CADAGENT_PUMP"]), TimeSpan.FromSeconds(90));
        var replies = new JsonArray();
        var client = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            if (talk.Connects)
                try { await Converse(client, talk.Sends, replies); }
                catch (OperationCanceledException) { replies.Add("no answer within 60 s"); }
            if (talk.Leaves) await client.DisposeAsync();
            var played = await console;
            var said = played.Output.Split('\n').Select(line => line.Trim()).Where(line => line.Contains("CADAGENT_") && line != LeftEarly).Select(Steady).ToArray();
            var heard = JsonSerializer.SerializeToElement(new { replies, exit = played.ExitCode, said });
            File.WriteAllText($"{side.Folder}/{talk.Name}.json", heard.GetRawText());
            return heard;
        }
        finally { await client.DisposeAsync(); }
    }

    static async Task Converse(NamedPipeClientStream client, string[] sends, JsonArray replies)
    {
        using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await client.ConnectAsync(patience.Token);
        using var reader = new StreamReader(client, leaveOpen: true);
        foreach (var send in sends)
        {
            try { await client.WriteAsync(Encoding.UTF8.GetBytes(send), patience.Token); }
            catch (IOException) { }
            for (var wanted = Math.Max(1, send.Count(c => c == '\n')); wanted > 0; wanted--)
            {
                string? line;
                try { line = await reader.ReadLineAsync(patience.Token); }
                catch (IOException) { line = null; }
                if (line is null) { replies.Add("closed"); return; }
                var reply = JsonNode.Parse(line)!.AsObject();
                Diff.LeaveOutBuildAndTimes(reply);
                replies.Add(reply);
            }
        }
    }

    static string Steady(string line)
    {
        const string Status = "CADAGENT_STATUS: ";
        if (!line.StartsWith(Status, StringComparison.Ordinal)) return line;
        var status = JsonNode.Parse(line[Status.Length..])!.AsObject();
        status.Remove("build_id");
        status.Remove("pipe_name");
        return Status + status.ToJsonString();
    }
}
