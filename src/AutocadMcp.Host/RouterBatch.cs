using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using AutocadMcp.Ir;

namespace AutocadMcp.Host;

public sealed class RouterBatch(Services services, RouterArguments asked)
{
    const int PerConsole = 16, MostParts = 4;
    static readonly TimeSpan Usual = TimeSpan.FromMinutes(10);

    readonly Home home = services.Home;
    readonly ConcurrentQueue<JsonObject> said = [];

    sealed record Item(JsonNode? Index, string Operation, JsonNode? Args, string File);

    sealed record Outcome(Item Item, string Status, string Code, JsonNode? Warnings = null);

    public async Task<JsonObject> Read(CancellationToken stop)
    {
        if (!File.Exists(asked.InputPath)) return Refuse("run-native-batch requires -InputPath <existing.dwg>.");
        if (!File.Exists(asked.OpListPath)) return Refuse($"run-native-batch requires -OpListPath <ops.json> (JSON array of op ids). Got: '{asked.OpListPath}'");
        if (List(asked.OpListPath, "op", out var refusal) is not { } list) return refusal!;
        if (Original.Unreadable(asked.InputPath) is { } locked) return Refuse(locked);

        var folder = RouterJob.Folder(home, asked, "native_batch");
        var results = Directory.CreateDirectory(Path.Combine(folder, "results")).FullName;
        var items = new List<Item>();
        for (var i = 0; i < list.Length; i++)
        {
            var id = Asked(list[i]);
            if (id.Length > 0) items.Add(new(i + 1, id, (list[i] as JsonObject)?["args"], Path.Combine(results, $"{i + 1:D3}_{string.Concat(id.Take(80).Select(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-' ? c : '_'))}.json")));
        }
        foreach (var item in items) File.Delete(item.File);
        var before = Digest.OfFile(asked.InputPath);
        var limit = Stopwatch.StartNew();
        var parts = await Task.WhenAll(Split(items).Select(part => Run(part.Items, part.AsDocument, limit, stop)));
        var done = parts.SelectMany(p => p).OrderBy(o => (int)o.Item.Index!).ToArray();
        var missing = done.Count(o => o.Status == "no_result");
        var unchanged = Digest.OfFile(asked.InputPath) == before;
        var told = new JsonObject
        {
            ["schema"] = Names.Of("autocad_native_batch.v1"),
            ["status"] = missing > 0 || !unchanged ? "PARTIAL" : done.All(o => o.Status == "ok") ? "PASS" : "COMPLETED_WITH_ERRORS",
            ["engine_exit_code"] = Exit(done),
            ["ops_total"] = done.Length,
            ["reached_native"] = done.Length - missing,
            ["no_result"] = missing,
            ["original_input"] = asked.InputPath,
            ["original_unchanged"] = unchanged,
            ["run_out"] = folder,
            ["bucket_counts"] = Buckets(done),
            ["results"] = Rows(done)
        };
        Remark(told);
        return told;
    }

    void Remark(JsonObject told)
    {
        foreach (var body in said) Answer.Pass(body, told);
    }

    public async Task<JsonObject> Write(CancellationToken stop)
    {
        if (!File.Exists(asked.InputPath)) return Refuse("run-native-write-batch requires -InputPath <staged.dwg> (an engine-owned staged copy; NEVER an original).");
        if (!File.Exists(asked.JobListPath)) return Refuse($"run-native-write-batch requires -JobListPath <jobs.json> (JSON array of {{index, operation, job_file, result_file}}). Got: '{asked.JobListPath}'");
        if (List(asked.JobListPath, "job", out var refusal) is not { } list) return refusal!;

        var items = new List<Item>();
        var sources = list.Select(entry => Name(entry, "job_file")).Append(asked.JobListPath).Where(File.Exists).Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in list)
        {
            var (index, job, result) = (entry is JsonObject body ? body["index"]?.DeepClone() : null, Name(entry, "job_file"), Name(entry, "result_file"));
            if (!File.Exists(job)) return Refuse($"job_file missing on disk: '{job}' (index {index})");
            if (result.Length == 0) return Refuse($"result_file not set for job index {index}");
            if (Request(job) is not { } request) return Refuse($"job_file is not a JSON object with an operation: '{job}' (index {index})");
            if (sources.Contains(Path.GetFullPath(result)) || !NativeResult.MayReplace(result)) return Refuse($"result_file is a file that is not the result of a job: '{result}' (index {index}); give another name");
            items.Add(new(index, Name(request["operation"]), request, Path.GetFullPath(result)));
        }

        var folder = RouterJob.Folder(home, asked, "native_write_batch");
        foreach (var item in items) File.Delete(item.File);
        Outcome[] done;
        string? code = null, why = null, backup = null;
        Original? drawing = null;
        try
        {
            drawing = new Original(asked.InputPath, folder);
            var saveAs = drawing.Beside();
            var order = new Order(Path.GetFullPath(asked.InputPath), Steps(items), saveAs) { AsDocument = items.Any(NeedsDocument), Limit = asked.BatchLimit ?? Usual + TimeSpan.FromMilliseconds(500 * items.Count) };
            try
            {
                var answer = await services.Engine.Run(order, stop);
                done = Outcomes(items, answer);
                (code, why) = ((string?)answer.Body["error_code"], (string?)answer.Body["error"]);
                if (answer.Ok)
                {
                    backup = drawing.PutAside(await drawing.Replace(saveAs, services.Engine, stop), $"before.{Guid.NewGuid().ToString("N")[..8]}.dwg");
                    said.Enqueue(answer.Body);
                    said.Enqueue(drawing.Opened!.Body);
                }
            }
            finally { drawing.PutAside(saveAs); }
        }
        catch (EngineFailure e)
        {
            (code, why) = (e.Code, e.Message);
            done = [.. items.Select(i => Filed(i, e.Code))];
        }

        var ok = done.Count(o => o.Status == "ok");
        var told = new JsonObject
        {
            ["schema"] = Names.Of("autocad_native_write_batch.v1"),
            ["status"] = backup is not null && ok == items.Count ? "PASS" : ok > 0 ? "PARTIAL" : "FAILED",
            ["engine_exit_code"] = backup is null ? -3 : 0,
            ["ops_total"] = done.Length,
            ["ops_ok"] = ok,
            ["no_result"] = done.Count(o => o.Status == "no_result"),
            ["qsave_done"] = backup is not null,
            ["staged_dwg"] = asked.InputPath,
            ["before_dwg"] = backup,
            ["run_out"] = folder,
            ["bucket_counts"] = Buckets(done),
            ["results"] = Rows(done)
        };
        if (code is not null) (told["error_code"], told["detail"]) = (code, why);
        Remark(told);
        if (drawing?.Aside is { } aside) told["set_aside"] = aside;
        Json.Save(told, Path.Combine(folder, "write_batch_result.json"));
        return told;
    }

    IEnumerable<(Item[] Items, bool AsDocument)> Split(List<Item> items)
    {
        if (items.Any(Writes)) return [([.. items], items.Any(NeedsDocument))];
        var plain = items.Where(i => !NeedsDocument(i)).ToArray();
        var bound = items.Where(NeedsDocument).ToArray();
        var parts = Math.Clamp((plain.Length + PerConsole - 1) / PerConsole, 1, MostParts);
        var each = plain.Chunk(Math.Max(1, (plain.Length + parts - 1) / parts)).Select(c => (c, false));
        return bound.Length > 0 ? each.Append((bound, true)) : each;
    }

    async Task<List<Outcome>> Run(Item[] items, bool asDocument, Stopwatch clock, CancellationToken stop)
    {
        var done = new List<Outcome>();
        while (items.Length > 0)
        {
            var left = (asked.BatchLimit ?? Usual) - clock.Elapsed;
            if (left <= TimeSpan.Zero) return [.. done, .. items.Select(i => new Outcome(i, "no_result", "TIMEOUT"))];
            try
            {
                var answer = await services.Engine.Run(new Order(Path.GetFullPath(asked.InputPath), Steps(items)) { AsDocument = asDocument, Limit = left }, stop);
                said.Enqueue(answer.Body);
                return [.. done, .. Outcomes(items, answer)];
            }
            catch (EngineFailure e)
            {
                var finished = items.TakeWhile(i => NativeResult.Finished(i.File)).ToArray();
                done.AddRange(finished.Select(i => Filed(i, e.Code)));
                items = items[finished.Length..];
                if (items.Length == 0) return done;
                if (e.Code != "CONSOLE_DIED") return [.. done, .. items.Select(i => new Outcome(i, "no_result", e.Code))];
                done.Add(new(items[0], "no_result", e.Code));
                items = items[1..];
            }
        }
        return done;
    }

    static Step[] Steps(IEnumerable<Item> items) => [.. items.Select(i => new Step(i.Operation, i.Args) { Answer = i.File })];

    static Outcome[] Outcomes(IReadOnlyList<Item> items, Answer answer)
    {
        var steps = answer.Body["steps"] as JsonArray ?? [];
        return [.. items.Select((item, i) =>
        {
            if (i >= steps.Count) return new Outcome(item, "no_result", steps.Count == 0 ? (string?)answer.Body["error_code"] ?? "" : "");
            return new Outcome(item, (string?)steps[i]!["status"] ?? "error", (string?)steps[i]!["error_code"] ?? "", steps[i]![Answer.Warnings]);
        })];
    }

    static Outcome Filed(Item item, string code)
    {
        if (!NativeResult.Finished(item.File)) return new(item, "no_result", code);
        try
        {
            using var result = Json.Open(item.File);
            return new(item, result.RootElement.GetProperty("status").GetString()!, result.RootElement.TryGetProperty("error_code", out var given) ? given.GetString()! : "");
        }
        catch (JsonException) { return new(item, "unparseable_result", ""); }
    }

    static int Exit(Outcome[] done) => done.FirstOrDefault(o => o.Status == "no_result") is { } lost ? lost.Code == "TIMEOUT" ? -2 : -3 : 0;

    static JsonObject Buckets(Outcome[] done) =>
        new(done.CountBy(o => o.Code.Length > 0 && o.Status == "error" ? $"error:{o.Code}" : o.Status).Select(b => KeyValuePair.Create(b.Key, (JsonNode?)b.Value)));

    static JsonArray Rows(Outcome[] done) => new([.. done.Select(o =>
    {
        var row = new JsonObject
        {
            ["index"] = o.Item.Index?.DeepClone(),
            ["operation"] = o.Item.Operation,
            ["status"] = o.Status,
            ["engine"] = o.Status == "no_result" ? "" : Builder.Extractor,
            ["error_code"] = o.Code,
            ["result_file"] = o.Item.File
        };
        if (o.Warnings is { } warnings) row[Answer.Warnings] = warnings.DeepClone();
        return row;
    })]);

    static JsonNode?[]? List(string path, string kind, out JsonObject? refusal)
    {
        refusal = null;
        try
        {
            JsonNode?[] items = Json.Parse(File.ReadAllText(path)) switch { JsonArray list => [.. list], { } only => [only], null => [] };
            if (items.Any(i => Asked(i).Length > 0)) return items;
            refusal = Refuse($"{kind} list is empty: {path}");
        }
        catch (JsonException) { refusal = Refuse($"{kind} list is not valid JSON: {path}"); }
        return null;
    }

    static JsonObject? Request(string path)
    {
        try { return Json.Parse(File.ReadAllText(path)) is JsonObject job && Name(job["operation"]).Length > 0 ? job : null; }
        catch (JsonException) { return null; }
    }

    bool Writes(Item item) => home.Operations.Find(item.Operation) is { Mode: not "read" };

    bool NeedsDocument(Item item) => home.Operations.Find(item.Operation)?.Needs == "document";

    static string Asked(JsonNode? entry) => Name(entry, "operation") is { Length: > 0 } named ? named : entry is JsonValue value && value.TryGetValue(out string? text) ? text.Trim() : entry?.ToJsonString() ?? "";

    static string Name(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text.Trim() : "";

    static string Name(JsonNode? entry, string key) => Name((entry as JsonObject)?[key]);

    static JsonObject Refuse(string detail) => new() { ["status"] = "ERROR", ["detail"] = detail };
}
