using System.Text.Json;
using System.Text.Json.Nodes;
using AutocadMcp.Ir;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AutocadMcp.Host;

public static class Server
{
    public const string Name = "cadagent-mcp";

    public static async Task Serve(Services services, Stream input, Stream output, CancellationToken stop)
    {
        var listed = new ListToolsResult
        {
            Tools = [.. Tools.All.Where(t => t.Listed).Select(t => new ModelContextProtocol.Protocol.Tool { Name = t.Name, Description = t.Summary, InputSchema = Element(t.Schema()) })]
        };
        var options = new McpServerOptions
        {
            ServerInfo = new Implementation { Name = Name, Version = Version },
            Handlers = new McpServerHandlers
            {
                ListToolsHandler = (_, _) => ValueTask.FromResult(listed),
                CallToolHandler = async (request, cancel) => Wrap(await Envelope(request.Params!.Name, Given(request.Params), services, cancel))
            }
        };
        var exchange = new Exchange();
        await using var server = McpServer.Create(new StreamServerTransport(exchange.Requests(input), exchange.Answers(output), Name), options);
        await server.RunAsync(stop);
    }

    public static string Version => typeof(Server).Assembly.GetName().Version!.ToString(3);

    public static async Task<JsonObject> Envelope(string name, JsonObject given, Services services, CancellationToken stop)
    {
        var tool = Tools.Find(name);
        if (tool is null) return new JsonObject { ["ok"] = false, ["status"] = "error", ["error"] = $"unknown tool: {name}", ["tool"] = name };
        try { return new JsonObject { ["ok"] = true, ["result"] = await tool.Answer(given, services, stop) }; }
        catch (OperationCanceledException) { throw; }
        catch (BadCall e) { return new JsonObject { ["ok"] = false, ["status"] = "error", ["error"] = e.Message, ["tool"] = name }; }
        catch (Exception e) { return new JsonObject { ["ok"] = false, ["status"] = "error", ["error"] = $"{name} failed: {e.GetType().Name}: {e.Message}", ["tool"] = name }; }
    }

    static JsonObject Given(CallToolRequestParams request) =>
        new((request.Arguments ?? new Dictionary<string, JsonElement>()).Select(a => KeyValuePair.Create(a.Key, Node(a.Value))));

    static CallToolResult Wrap(JsonObject payload)
    {
        var text = payload.ToJsonString(Json.Tight);
        return new CallToolResult { Content = [new TextContentBlock { Text = text }], StructuredContent = JsonElement.Parse(text), IsError = !(bool)payload["ok"]! };
    }

    static JsonNode? Node(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        JsonValueKind.Object => JsonObject.Create(value),
        JsonValueKind.Array => JsonArray.Create(value),
        _ => JsonValue.Create(value)
    };

    static JsonElement Element(JsonNode node) => JsonElement.Parse(node.ToJsonString());
}
