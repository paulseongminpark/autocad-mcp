using System.Text.Json;
using System.Text.Json.Nodes;
using AutocadMcp.Ir;

namespace AutocadMcp.Host;

public sealed record Executed(int Code, JsonNode? Output);

public static class Router
{
    public static Task<int> Run(string[] args, Services services, TextWriter output, TextWriter errors, CancellationToken stop) =>
        Run(args, services, Window.Attach, output, errors, stop);

    public static async Task<int> Run(string[] args, Services services, Func<IWindow?> attach, TextWriter output, TextWriter errors, CancellationToken stop)
    {
        try
        {
            var asked = new RouterArguments(args);
            var answer = await Answer(asked, At(asked.RouterHome, services), attach, stop);
            await output.WriteLineAsync(answer.ToJsonString(Json.Pretty));
            return 0;
        }
        catch (Exception e) when (e is RouterRefusal or EngineFailure or IOException or UnauthorizedAccessException or JsonException)
        {
            await errors.WriteLineAsync(e.Message);
            return 1;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            await errors.WriteLineAsync(e.ToString());
            return 1;
        }
    }

    static Services At(string root, Services given)
    {
        if (root.Length == 0 || Path.GetFullPath(root).TrimEnd('\\') == Path.GetFullPath(given.Home.Root).TrimEnd('\\')) return given;
        var home = new Home(Path.GetFullPath(root));
        return new(home, new Consoles(home));
    }

    static async Task<JsonObject> Answer(RouterArguments asked, Services services, Func<IWindow?> attach, CancellationToken stop)
    {
        var home = services.Home;
        if (asked.Action is "run-native-batch") return await new RouterBatch(services, asked).Read(stop);
        if (asked.Action is "run-native-write-batch") return await new RouterBatch(services, asked).Write(stop);
        if (asked.Action is "explain" && asked.Operation.Length > 0) return Explain(home, asked.Operation);

        var routes = RouterRoutes.Load(asked.ConfigPath.Length > 0 ? asked.ConfigPath : Path.Combine(home.Config, "autocad_router_capabilities.json"));
        var tools = new RouterTools(home, asked.PythonExe);
        if (asked.Action is "status")
        {
            var status = await tools.Status(routes, stop);
            Json.Save(status, StatusFile(home));
            return status;
        }

        var selection = await routes.Select(asked.Intent, asked.Route, async id => (await tools.Of(id, stop)).Available);
        if (asked.Action is "select")
            return Told("autocad_router_selection.v2", "PASS", ("selection", selection), ("status_path", StatusFile(home)));
        if (asked.Action is "explain")
            return Told("autocad_router_explain.v2", "PASS", ("selection", selection), ("capabilities", new JsonArray([.. routes.Records.Select(r => r.DeepClone())])));

        var route = (string)selection["selected_route"]!;
        if (!(bool)selection["available"]!)
            return Told("autocad_router_run.v2", "UNAVAILABLE", ("selection", selection), ("detail", $"Selected route '{route}' is not available on this machine; refusing to fake a run."));
        var ran = route switch
        {
            RouterRoutes.Drawing => await new RouterDrawing(services, asked, attach).Run(stop),
            RouterRoutes.Libredwg => await Libredwg.Run(Libredwg.Program, asked.InputPath, () => home.NewRun(route), stop),
            _ => await tools.Python.Run(route, asked, stop)
        };
        return Told("autocad_router_run.v2", ran.Code == 0 ? "PASS" : "ROUTE_NONZERO", ("selection", selection), ("executed_route", route),
            ("execution", new JsonObject { ["engine_exit_code"] = ran.Code, ["engine_output"] = ran.Output }));
    }

    static JsonObject Explain(Home home, string id)
    {
        const string Schema = "autocad_router_operation_explain.v1";
        var registry = Path.Combine(home.Config, "operations.json");
        return home.Operations.Find(id) is { } operation
            ? Told(Schema, "PASS", ("operation", id), ("registry_operation_status", operation.Status), ("registry_path", registry), ("record", operation.Record.DeepClone()))
            : Told(Schema, "NOT_FOUND", ("operation", id), ("registry_path", registry), ("reason", $"Operation '{id}' is not in the operation registry."));
    }

    static string StatusFile(Home home) => Path.Combine(home.Runs, "router_status_latest.json");

    public static JsonObject Told(string schema, string status, params (string Name, JsonNode? Value)[] rest) =>
        new([KeyValuePair.Create("timestamp", (JsonNode?)DateTimeOffset.Now.ToString("o")), KeyValuePair.Create("schema", (JsonNode?)Names.Of(schema)), KeyValuePair.Create("status", (JsonNode?)status), .. rest.Select(r => KeyValuePair.Create(r.Name, r.Value))]);
}
