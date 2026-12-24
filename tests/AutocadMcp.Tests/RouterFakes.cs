using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using AutocadMcp.Host;
using AutocadMcp.Ir;

namespace AutocadMcp.Tests;

sealed class RouterBench : IEngine
{
    static readonly CancellationToken Stop = TestContext.Current.CancellationToken;

    public string Folder { get; } = Scratch.New("router");
    public List<Order> Orders { get; } = [];
    public List<Script> Scripts { get; } = [];
    public Func<Step, JsonObject> Does { get; set; } = step => new() { ["result"] = new JsonObject { ["did"] = step.Operation }, ["status"] = "ok" };
    public Func<Order, Answer?> Instead { get; set; } = _ => null;
    public Func<Script, Played> Plays { get; set; } = _ => new(0, "", 1);
    public Action Opens { get; set; } = () => { };
    public IWindow? Window { get; set; }

    readonly Home home;

    public RouterBench()
    {
        Directory.CreateDirectory(Path.Combine(Folder, "home", "config"));
        Json.Save(new JsonObject
        {
            ["operations"] = new JsonArray(
                Operation("inspect.layers", "read"), Operation("inspect.blocks", "read"), Operation("inspect.view", "read", needs: "document"),
                Operation("write.line", "write_copy", also: "write_original"), Operation("live.selection", "read", needs: "window"))
        }, Path.Combine(Folder, "home", "config", "operations.json"));
        home = new(Path.Combine(Folder, "home"), Path.Combine(Folder, "local"));
    }

    static JsonNode Operation(string id, string mode, string? also = null, string? needs = null)
    {
        var record = new JsonObject { ["id"] = id, ["family"] = "test", ["status"] = "implemented", ["summary"] = id, ["write_mode"] = mode };
        if (also is not null) record["also"] = new JsonArray(also);
        if (needs is not null) record["needs"] = needs;
        return record;
    }

    public string Write(string name, string content)
    {
        var path = Path.Combine(Folder, name);
        File.WriteAllText(path, content);
        return path;
    }

    public string Drawing(string name = "도면.dwg") => Write(name, "original");

    public async Task<(int Code, JsonObject Told)> Run(params string[] args)
    {
        var ran = await new RouterDrawing(new(home, this), new(args), () => Window).Run(Stop);
        return (ran.Code, ran.Output as JsonObject ?? new() { ["text"] = ran.Output?.DeepClone() });
    }

    public Task<JsonObject> Call(string tool, JsonObject given) => Tools.Find(tool)!.Answer(given, new(home, this), Stop);

    public Task<JsonObject> Read(params string[] args) => new RouterBatch(new(home, this), new(args)).Read(Stop);

    public Task<JsonObject> Commit(params string[] args) => new RouterBatch(new(home, this), new(args)).Write(Stop);

    public Task<Answer> Run(Order order, CancellationToken stop)
    {
        lock (Orders) Orders.Add(order);
        return Task.FromResult(Instead(order) ?? Work(order));
    }

    public Task<Played> Play(Script script, CancellationToken stop)
    {
        Scripts.Add(script);
        Opens();
        script.Opened?.Invoke();
        return Task.FromResult(Plays(script));
    }

    public Answer Work(Order order)
    {
        var steps = new JsonArray();
        foreach (var step in order.Steps)
        {
            var done = Does(step);
            done.Insert(0, "operation", step.Operation);
            if (step.Answer is { } file)
            {
                var filed = done.DeepClone().AsObject();
                filed.Insert(0, "engine", "native_objectarx");
                filed.Insert(0, "schema", "autocad_mcp.autocad_native_job_result.v1");
                File.WriteAllText(file, filed.ToJsonString());
                done.Remove("result");
            }
            steps.Add((JsonNode)done);
            if ((string?)done["status"] != "ok" && order.SaveAs is not null) break;
        }
        var ok = steps.All(s => (string?)s!["status"] == "ok");
        if (ok && order.SaveAs is not null) File.WriteAllText(order.SaveAs, File.ReadAllText(order.Drawing!) + "+" + string.Join('+', order.Steps.Select(s => s.Operation)));
        return new(new() { ["steps"] = steps, ["status"] = ok ? "ok" : "error" }, "fake", 1);
    }

    public static JsonObject Error(string code, string text) => new() { ["status"] = "error", ["error_code"] = code, ["error"] = text };
}

sealed class FakeWindow : IWindow
{
    public string? Version { get; init; } = "26.0";
    public string? Drawing { get => Asking > 0 ? throw new COMException("the call was rejected by the callee") : drawing; set => drawing = value; }
    public bool Idle => Asking == 0 || --Asking == 0;
    public int Asking { get; set; }
    public TimeSpan Patience => TimeSpan.FromSeconds(1);
    public List<string> Sent { get; } = [];
    public Action<string> Does { get; set; } = _ => { };
    public bool Closed { get; private set; }
    string? drawing = @"C:\open\열린 도면.dwg";

    public void Send(string commands)
    {
        Sent.Add(commands);
        Does(commands);
    }

    public void Dispose() => Closed = true;
}
