using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AutocadMcp.Compare;

sealed record Case(string Id, string Drawing, JsonArray Steps, string[] Answers)
{
    static readonly JsonSerializerOptions Readable = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    static readonly Dictionary<string, string> Seeds = new()
    {
        ["enriched"] = "enriched_seed_20260716.dwg", ["blank"] = "blank_seed.dwg", ["native"] = "native_sample.dwg", ["array"] = "assoc_array_seed.dwg"
    };

    public static string Fixture(string root, string name) => Path.GetFullPath(Path.Combine(root, "tests", "fixtures", Seeds.GetValueOrDefault(name, name))).Replace('\\', '/');

    public static (List<Case> Run, int Skipped) Load(string root, IReadOnlyCollection<string> families, IReadOnlyCollection<Regex> operations, bool window)
    {
        List<Case> run = [];
        var skipped = 0;
        foreach (var path in Directory.GetFiles(Path.Combine(root, "tests", "AutocadMcp.Compare", "cases"), "*.json").Order(StringComparer.Ordinal))
        {
            var family = Path.GetFileNameWithoutExtension(path);
            if (families.Count > 0 && !families.Contains(family)) continue;
            foreach (var (i, node) in JsonNode.Parse(File.ReadAllText(path))!.AsArray().Index())
            {
                var one = node!.AsObject();
                var steps = one["steps"]?.AsArray() ?? [new JsonObject { ["op"] = one["op"]!.DeepClone(), ["args"] = one["args"]?.DeepClone() }];
                if (operations.Count > 0 && !steps.Any(s => operations.Any(o => o.IsMatch((string)s!["op"]!)))) continue;
                if ((string?)one["host"] is "full" != window) { skipped++; continue; }
                var id = $"{family}.{one["op"] ?? steps[^1]!["op"]}.{one["name"]?.ToString() ?? i.ToString()}";
                run.Add(new(id, Fixture(root, (string?)one["dwg"] ?? "enriched"), steps, [.. one["answers"]?.AsArray().Select(a => (string)a!) ?? []]));
            }
        }
        if (run.GroupBy(c => c.Id).FirstOrDefault(g => g.Count() > 1) is { } twice) throw new InvalidDataException($"two cases are named {twice.Key}");
        return (run, skipped);
    }

    public string Order(string fixtures, string folder)
    {
        var steps = new JsonArray([.. Steps.Select(s => new JsonObject { ["operation"] = s!["op"]!.DeepClone(), ["args"] = s["args"]?.DeepClone() ?? new JsonObject() })]);
        return new JsonObject { ["steps"] = steps }.ToJsonString(Readable)
            .Replace("$FIXTURES", fixtures)
            .Replace("$OUT", folder);
    }
}
