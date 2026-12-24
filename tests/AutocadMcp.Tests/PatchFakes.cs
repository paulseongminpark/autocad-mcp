using System.Security.Cryptography;
using System.Text.Json.Nodes;
using AutocadMcp.Host;
using AutocadMcp.Ir;

namespace AutocadMcp.Tests;

sealed class FakeEngine : IEngine
{
    public List<Order> Orders { get; } = [];
    public Func<Order, Answer?> Instead { get; set; } = _ => null;
    public Action<Order> Afterwards { get; set; } = _ => { };
    public Func<Answer, Answer> Answers { get; set; } = answer => answer;
    public string? Warning { get; set; }
    public IEnumerable<string> Operations => Orders.SelectMany(o => o.Steps).Select(s => s.Operation);
    public Order Writing => Orders.Single(o => o.SaveAs is not null);

    public Task<Answer> Run(Order order, CancellationToken stop)
    {
        Orders.Add(new(order.Drawing, [.. order.Steps.Select(s => s with { Args = s.Args?.DeepClone() })], order.SaveAs) { Limit = order.Limit, CarryOn = order.CarryOn });
        var answer = Instead(order) ?? new(Work(order), "", 1);
        Afterwards(order);
        return Task.FromResult(Answers(answer));
    }

    public Task<Played> Play(Script script, CancellationToken stop) => throw new InvalidOperationException("a patch plays no script");

    JsonObject Work(Order order)
    {
        if (!File.Exists(order.Drawing)) return Fault("DRAWING_NOT_FOUND", order.Drawing!);
        JsonObject drawing;
        try { drawing = Json.ReadObject(order.Drawing!); }
        catch (System.Text.Json.JsonException) { return Fault("eBadDwgHeader", "not a drawing"); }
        var steps = new JsonArray();
        foreach (var step in order.Steps)
        {
            var done = Do(drawing, step, steps);
            done["operation"] = step.Operation;
            if (Warning is not null) done["warnings"] = new JsonArray(Warning);
            steps.Add((JsonNode)done);
            if ((string?)done["status"] != "ok" && order.SaveAs is not null && !order.CarryOn) break;
        }
        var ok = steps.All(s => (string?)s!["status"] == "ok");
        var body = new JsonObject { ["steps"] = steps, ["status"] = ok ? "ok" : "error" };
        var saves = ok || order.CarryOn && steps.Any(s => s!["answer"] is null && (string?)s["status"] == "ok");
        if (!saves || order.SaveAs is not { } file) return body;
        if (File.Exists(file)) return Fault("OUTPUT_EXISTS", file);
        File.WriteAllText(file, drawing.ToJsonString());
        body["saved"] = new JsonObject { ["path"] = file, ["bytes"] = new FileInfo(file).Length, ["sha256"] = Digest.OfFile(file) };
        return body;
    }

    static JsonObject Do(JsonObject drawing, Step step, JsonArray before)
    {
        var result = Change(drawing, step.Operation, (JsonObject?)Tied(step.Args, before) ?? []);
        if (step.Answer is null || result["result"] is null) return result;
        File.WriteAllText(step.Answer, result.ToJsonString());
        return new() { ["answer"] = step.Answer, ["status"] = "ok" };
    }

    static JsonNode? Tied(JsonNode? args, JsonArray before) => args switch
    {
        JsonObject link when link["$step"] is { } n => At(before[(int)n]!["result"], (string)link["at"]!)?.DeepClone(),
        JsonObject body => new JsonObject(body.Select(p => KeyValuePair.Create(p.Key, Tied(p.Value, before)))),
        JsonArray list => new JsonArray([.. list.Select(v => Tied(v, before))]),
        _ => args?.DeepClone()
    };

    static JsonNode? At(JsonNode? node, string path) => path.Split('.').Aggregate(node, (n, name) => n is JsonArray list ? list[int.Parse(name)] : n![name]);

    static JsonObject Change(JsonObject drawing, string operation, JsonObject args)
    {
        var entities = (JsonArray)drawing["entities"]!;
        var found = args["handle"] is { } handle ? entities.FirstOrDefault(e => (string)e!["handle"]! == (string)handle!) : null;
        if (args.ContainsKey("handle") && found is null) return Fault("ENTITY_NOT_FOUND", $"no entity {args["handle"]}");
        switch (operation)
        {
            case "inspect.database.graph": return Ok((JsonObject)drawing.DeepClone());
            case "write.layer.create":
                ((JsonArray)drawing["layers"]!).Add((JsonNode)args["name"]!.DeepClone());
                return Ok(new() { ["created"] = true });
            case "modify.entity.common":
                found!["layer"] = args["set_layer"]!.DeepClone();
                return Ok(new() { ["modified"] = true });
            case "modify.entity.erase":
                entities.Remove(found);
                return Ok(new() { ["erased"] = true });
            case "modify.entity.xdata":
                var data = found!["xdata"] as JsonObject ?? [];
                found["xdata"] = data = (JsonObject)data.DeepClone();
                data.Remove((string)args["app_name"]!);
                if (args["values"] is JsonArray { Count: > 0 } values) data[(string)args["app_name"]!] = values.DeepClone();
                return Ok(new() { ["set"] = true });
            case "write.block.relink_hatch_assoc": return Ok((JsonObject)args.DeepClone());
            default:
                if (!operation.StartsWith("write.")) return Fault("UNKNOWN_OPERATION", operation);
                var made = $"N{entities.Count}";
                entities.Add((JsonNode)new JsonObject { ["handle"] = made, ["dxf_name"] = operation.Split('.')[^1].ToUpperInvariant(), ["layer"] = args["layer"]?.DeepClone() ?? "0" });
                return Ok(new() { ["created"] = true, [operation == "write.block.append_entity" ? "new_handle" : "handle"] = made });
        }
    }

    static JsonObject Ok(JsonObject result) => new() { ["result"] = result, ["status"] = "ok" };

    static JsonObject Fault(string code, string message) => new() { ["status"] = "error", ["error_code"] = code, ["error"] = message };
}

sealed class PatchBench
{
    public string Root { get; } = Scratch.New("patch");
    public FakeEngine Engine { get; } = new();
    public string Drawing => Path.Combine(Root, "input.dwg");
    public string Out => Path.Combine(Root, "out");
    public string Output => Path.Combine(Out, "staged_output.dwg");

    public PatchParts Parts { get; set; } = new(
        (graph, _, to) =>
        {
            var drawing = (JsonObject)Json.ReadObject(graph)["result"]!;
            Json.Save(new JsonObject
            {
                ["entities"] = drawing["entities"]!.DeepClone(), ["block_definitions"] = new JsonArray(),
                ["symbol_tables"] = new JsonObject { ["layers"] = new JsonArray([.. drawing["layers"]!.AsArray().Select(l => new JsonObject { ["name"] = l!.DeepClone() })]) },
                ["diagnostics"] = new JsonObject { ["entity_count"] = drawing["entities"]!.AsArray().Count }
            }, to);
        },
        (before, after, to) =>
        {
            var diff = new JsonObject { ["summary"] = new JsonObject { ["added"] = Json.ReadObject(after)["entities"]!.AsArray().Count - Json.ReadObject(before)["entities"]!.AsArray().Count } };
            Json.Save(diff, to);
            return diff["summary"];
        },
        (_, _, _, _, _) => new() { ["status"] = "pass" });

    public PatchBench(params string[] handles) =>
        File.WriteAllText(Drawing, new JsonObject
        {
            ["entities"] = new JsonArray([.. handles.Select(h => new JsonObject { ["handle"] = h, ["dxf_name"] = "LINE", ["layer"] = "0" })]), ["layers"] = new JsonArray("0")
        }.ToJsonString());

    public async Task<JsonObject> Call(string tool, params (string Name, JsonNode? Value)[] args)
    {
        var given = new JsonObject(args.Select(a => KeyValuePair.Create(a.Name, a.Value?.DeepClone())));
        return await Patching.Make(Parts).Single(t => t.Name == tool).Answer(given, new(new Home(Root), Engine), TestContext.Current.CancellationToken);
    }

    public Task<JsonObject> Apply(JsonNode patch, string? batch = null, string? into = null) =>
        Call("cad.patch_apply_staged", ("patch", patch), ("dwg_path", Drawing), ("out_dir", into ?? Out), ("batch", batch is null ? null : Json.Parse(batch)));

    public JsonArray Entities(string? file = null) => (JsonArray)Json.ReadObject(file ?? Output)["entities"]!;

    public string[] Files() => [.. Directory.EnumerateFiles(Out, "*", SearchOption.AllDirectories).Select(f => $"{f} {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f)))}").Order()];
}

static class PatchTexts
{
    public const string Grows = """[{"subject":"entity_count","op":"delta_ge","value":0}]""";
    public const string Line = """{"step_id":"line","operation":"create_line","args":{"start":[0,0,0],"end":[5,0,0],"layer":"0"}}""";

    public static JsonObject Make(string operations, string after = Grows, string before = "[]", string policy = """{"staged_copy":true,"write_mode":"write_copy"}""") => Json.ParseObject(
        $$"""{"schema":"autocad_mcp.cad_patch.v1","patch_id":"case","target_dwg":{"staged_path":"staged.dwg"},"operations":[{{operations}}],"preconditions":{{before}},"postconditions":{{after}},"policy":{{policy}}}""");

    public static JsonObject Recorded(string name) => Json.ReadObject(Repository.Data("patch", $"{name}.json"));
}
