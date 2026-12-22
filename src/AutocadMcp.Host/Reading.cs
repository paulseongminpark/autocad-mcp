using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using AutocadMcp.Ir;

namespace AutocadMcp.Host;

public static class Reading
{
    const string Operation = "inspect.database.graph";
    const string Route = "dwg_truth_autocad";
    const int Named = 20;

    static readonly TimeSpan Limit = TimeSpan.FromMinutes(40);

    public static readonly Tool[] Tools =
    [
        new("cad.inspect_drawing", "Read a whole DWG into dwg_graph_ir.json in the output folder: model and paper space, block definitions, symbol tables, layouts, xrefs, dictionaries and xrecords. The drawing is opened read-only and never copied or changed. The result names the file; query it with cad.query_entities.",
        [
            new("dwg", Kind.Text, "Path of the drawing.", true, Also: ["dwg_path"]),
            new("out", Kind.Text, "Folder for the result files. The files of an earlier read there are replaced.", true, Also: ["out_dir"]),
            new("mode", Kind.Text, "rich is the same as include_rich. Every mode reads the whole drawing.", Default: "graph"),
            new("include_rich", Kind.Flag, "What result_ref names. true: native_cad_job_result.json, all that AutoCAD said. false: extract.json, the entities of model space with one flat record each.", Default: "false")
        ], Inspect)
    ];

    static async Task<JsonObject> Inspect(Call call)
    {
        var read = new Files(Path.GetFullPath(call.Text("out")));
        var dwg = Path.GetFullPath(call.Text("dwg"));
        var rich = call.Flag("include_rich") || call.Text("mode") == "rich";
        read.Clear();

        if (!File.Exists(dwg)) return Blocked("input DWG not found");
        long bytes;
        string before;
        try { (bytes, before) = (new FileInfo(dwg).Length, await Digest.OfFileAsync(dwg, call.Stop)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Blocked($"input DWG cannot be read: {e.Message}"); }
        var input = new JsonObject { ["original_path"] = dwg, ["byte_size"] = bytes, ["sha256"] = before };
        Json.Save(Job(input), read.Job);

        Answer answer;
        try { answer = await call.Services.Engine.Run(new Order(dwg, [new Step(Operation) { Answer = read.Native }]) { Limit = Limit }, call.Stop); }
        catch (EngineFailure e) { return await Failed(e.Code, e.Message, e.Log); }
        var said = answer.Body?["steps"]?[0] ?? answer.Body;
        var (code, message) = ((string?)said?["error_code"], (string?)said?["error"]);
        var graph = File.Exists(read.Native) ? new GraphAnswer(await File.ReadAllBytesAsync(read.Native, call.Stop)) : null;
        if (graph is not { HasEntities: true }) return await Failed(code ?? "ROUTE_NONZERO_EXIT", message ?? "the engine gave no drawing data", answer.Console);

        var rehash = Digest.OfFileAsync(dwg, call.Stop);
        var native = Task.Run(() => Native(graph, code, message, read.Native));
        var listed = rich ? null : Task.Run(() => Extract.Save(graph, dwg, read.Extract));
        var built = Build(graph, new Origin(dwg, bytes, before, Now(), Producer(answer.By)), read.Ir);
        await native;
        var summary = listed is null ? null : (await listed).Summary;
        var after = await rehash;

        string[] reasons =
        [
            .. code is null && built.Incomplete.Length == 0 ? (string[])[] : [built.Incomplete.Length == 0 ? message ?? code! : $"AutoCAD could not read every entity completely; incomplete handles: {string.Join(", ", built.Incomplete.Take(Named))}"],
            .. after == before ? (string[])[] : ["the drawing changed while it was being read"]
        ];
        var status = reasons.Length == 0 ? "ok" : "partial";
        var result = Result(status, read);
        result["result_ref"] = rich ? read.Native : read.Extract;
        result["ir_ref"] = read.Ir;
        result["diagnostics"] = new JsonObject
        {
            ["entity_count"] = built.Entities,
            ["coverage_level"] = built.CoverageLevel,
            ["sections_present"] = new JsonArray([.. built.SectionsPresent.Select(s => JsonValue.Create(s))])
        };
        result["original"] = Original(before, after);
        if (code is not null) result["error"] = new JsonObject { ["code"] = code, ["message"] = message, ["retryable"] = false };
        result["artifacts"] = new JsonArray(new JsonObject { ["kind"] = "ir", ["ref"] = read.Ir });
        Json.Save(result, read.Result);
        var output = Output(code is null, dwg, read.Native, before, after, null);
        if (summary is not null)
        {
            var engine = output["execution"]!["engine_output"]!;
            engine["extract_json"] = read.Extract;
            engine["extract_summary"] = summary;
        }
        Json.Save(output, read.Output);

        var told = Told(status, read, read.Output);
        told["dwg_graph_ir"] = read.Ir;
        told["entity_count"] = built.Entities;
        told["original_unchanged"] = after == before;
        if (reasons.Length > 0) told["reason"] = string.Join("; ", reasons);
        return told;

        JsonObject Blocked(string reason)
        {
            Json.Save(Job(new JsonObject { ["original_path"] = dwg }), read.Job);
            var refused = Result("blocked", read);
            refused["error"] = new JsonObject { ["code"] = "PRECONDITION_FAILED", ["message"] = $"{reason}: {dwg}", ["retryable"] = false, ["details"] = new JsonObject { ["input_path"] = dwg } };
            Json.Save(refused, read.Result);
            var told = Told("blocked", read, null);
            told["reason"] = reason;
            return told;
        }

        async Task<JsonObject> Failed(string code, string message, string? log)
        {
            File.Delete(read.Native);
            var after = await Digest.OfFileAsync(dwg, call.Stop);
            var failed = Result("error", read);
            failed["error"] = new JsonObject { ["code"] = code, ["message"] = message, ["retryable"] = false, ["details"] = new JsonObject { ["stdout_ref"] = read.Output } };
            failed["original"] = Original(before, after);
            Json.Save(failed, read.Result);
            Json.Save(Output(false, dwg, null, before, after, log), read.Output);
            var told = Told("error", read, read.Output);
            told["original_unchanged"] = after == before;
            told["reason"] = message;
            return told;
        }
    }

    sealed record Files(string Folder)
    {
        public string Job => Path.Combine(Folder, "cad_job.json");
        public string Result => Path.Combine(Folder, "cad_result.json");
        public string Output => Path.Combine(Folder, "stdout.txt");
        public string Native => Path.Combine(Folder, "native_cad_job_result.json");
        public string Extract => Path.Combine(Folder, "extract.json");
        public string Ir => Path.Combine(Folder, "dwg_graph_ir.json");

        public void Clear()
        {
            Directory.CreateDirectory(Folder);
            foreach (var file in (string[])[Output, Result, Ir, Native, Extract]) File.Delete(file);
        }
    }

    public static Built Build(GraphAnswer graph, Origin origin, string path)
    {
        var made = path + ".tmp";
        Built built;
        using (var to = File.Create(made, 1 << 20)) built = Builder.Build(graph, origin, to);
        File.Move(made, path, true);
        return built;
    }

    static void Native(GraphAnswer graph, string? code, string? message, string path)
    {
        var fault = code is null ? "" : $",\"error_code\":{Text(code)},\"error\":{Text(message)}";
        using var to = File.Create(path);
        to.Write(Encoding.UTF8.GetBytes($"{{\"schema\":\"{Names.Of("autocad_native_job_result.v1")}\",\"engine\":\"{Builder.Extractor}\",\"operation\":\"{Operation}\",\"result\":"));
        to.Write(graph.Graph.Span);
        to.Write(Encoding.UTF8.GetBytes($"{fault},\"status\":\"{(code is null ? "ok" : "error")}\"}}"));

        static string Text(string? value) => JsonValue.Create(value ?? "").ToJsonString(Json.Tight);
    }

    public static JsonObject Producer(Maker? by)
    {
        var version = typeof(Reading).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+');
        return new()
        {
            ["code"] = new JsonObject { ["repo"] = "autocad-mcp", ["version"] = version[0], ["commit"] = version.ElementAtOrDefault(1) },
            ["engine"] = by is null ? null : new JsonObject { ["path"] = by.Autocad, ["file_version"] = by.AutocadVersion },
            ["native_modules"] = by is null ? [] : new JsonObject { [by.Engine] = by.EngineSha256 },
            ["operation"] = Operation,
            ["argv"] = new JsonArray([.. Environment.GetCommandLineArgs().Select(a => JsonValue.Create(a))])
        };
    }

    static JsonObject Job(JsonObject input) => new()
    {
        ["schema"] = Names.Of("autocad_sdk_job.v1"),
        ["operation"] = Operation,
        ["write_mode"] = "read",
        ["output_mode"] = "ir",
        ["issued_by"] = "cadctl",
        ["issued_at"] = Now(),
        ["route"] = Route,
        ["input"] = input
    };

    static JsonObject Result(string status, Files read) => new()
    {
        ["schema"] = Names.Of("autocad_sdk_result.v2"),
        ["operation"] = Operation,
        ["status"] = status,
        ["write_mode"] = "read",
        ["job_ref"] = read.Job
    };

    static JsonObject Told(string status, Files read, string? output) => new()
    {
        ["schema"] = Names.Of("cadctl.inspect.v1"),
        ["status"] = status,
        ["operation"] = Operation,
        ["cad_job"] = read.Job,
        ["cad_result"] = read.Result,
        ["stdout"] = output,
        ["result_status"] = status
    };

    static JsonObject Original(string before, string after) => new() { ["sha256_before"] = before, ["sha256_after"] = after, ["unchanged"] = after == before };

    static JsonObject Output(bool ok, string dwg, string? native, string before, string after, string? log)
    {
        var exit = ok ? 0 : -3;
        var engine = new JsonObject
        {
            ["status"] = ok ? "ok" : "native_cad_job_failed",
            ["operation"] = Operation,
            ["input"] = dwg,
            ["result_json"] = native,
            ["engine_exit_code"] = exit,
            ["save_command_issued"] = false,
            ["working_sha256_before"] = before,
            ["working_sha256_after"] = after
        };
        if (log is { Length: > 0 }) engine["stdout_tail"] = log;
        return new()
        {
            ["schema"] = Names.Of("autocad_router_run.v2"),
            ["status"] = ok ? "PASS" : "ROUTE_NONZERO",
            ["executed_route"] = Route,
            ["execution"] = new JsonObject { ["engine_exit_code"] = exit, ["engine_output"] = engine }
        };
    }

    public static string Now() => DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.ffffffzzz");
}
