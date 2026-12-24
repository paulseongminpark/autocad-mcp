using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AutocadMcp.Compare;

readonly record struct Change(string At, JsonElement? Old, JsonElement? New);

static class Diff
{
    static readonly JsonSerializerOptions Readable = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static JsonElement? Read(Side side, Case one)
    {
        var folder = side.Of(one);
        if (!File.Exists($"{folder}/state.json")) return null;
        var text = $"{{\"answer\":{File.ReadAllText($"{folder}/answer.json")},\"drawing\":{File.ReadAllText($"{folder}/state.json")}}}"
            .Replace(side.Folder, "$RUN", StringComparison.OrdinalIgnoreCase)
            .Replace(side.Folder.Replace("/", "\\\\"), "$RUN", StringComparison.OrdinalIgnoreCase);
        var read = JsonNode.Parse(text)!;
        LeaveOutBuildAndTimes(read["answer"]!.AsObject());
        if (File.Exists(Dialogs(side, one))) read["dialogs"] = JsonNode.Parse(File.ReadAllText(Dialogs(side, one)));
        return JsonSerializer.SerializeToElement(read);
    }

    public static string Dialogs(Side side, Case one) => $"{side.Of(one)}/dialogs.json";

    public static void LeaveOutBuildAndTimes(JsonObject answer)
    {
        foreach (var name in answer.Select(p => p.Key).Where(k => k == "build" || k.EndsWith("_ms")).ToArray()) answer.Remove(name);
    }

    public static List<Change> Between(JsonElement? old, JsonElement? now)
    {
        List<Change> found = [];
        if (old is { } a && now is { } b) Walk(a, b, "", found);
        else found.Add(new(old is null ? "no answer from the old engine" : "no answer from the new engine", old, now));
        return found;
    }

    public static void Print(string name, List<Change> changes, int show)
    {
        Console.WriteLine($"DIFF {name} ({changes.Count})");
        foreach (var change in changes.Take(show)) Console.WriteLine($"   {change.At}\n     old {Short(change.Old)}\n     new {Short(change.New)}");
    }

    static string Short(JsonElement? value)
    {
        var text = value is { } v ? JsonSerializer.Serialize(v, Readable) : "<none>";
        return text[..Math.Min(text.Length, 260)];
    }

    static void Walk(JsonElement old, JsonElement now, string at, List<Change> found)
    {
        if (old.ValueKind != now.ValueKind) { found.Add(new(at, old, now)); return; }
        switch (old.ValueKind)
        {
            case JsonValueKind.Object:
                var rest = new Dictionary<string, JsonElement>();
                foreach (var p in now.EnumerateObject()) rest[p.Name] = p.Value;
                foreach (var p in old.EnumerateObject())
                {
                    var place = at.Length == 0 ? p.Name : $"{at}.{p.Name}";
                    if (rest.Remove(p.Name, out var other)) Walk(p.Value, other, place, found);
                    else found.Add(new(place, p.Value, null));
                }
                foreach (var (name, value) in rest) found.Add(new($"{at}.{name}", null, value));
                break;
            case JsonValueKind.Array:
                var (before, after) = (old.GetArrayLength(), now.GetArrayLength());
                if (before != after) found.Add(new($"{at}.length", JsonSerializer.SerializeToElement(before), JsonSerializer.SerializeToElement(after)));
                foreach (var (i, (x, y)) in old.EnumerateArray().Zip(now.EnumerateArray()).Index()) Walk(x, y, $"{at}[{i}]", found);
                break;
            case JsonValueKind.Number:
                var (p1, p2) = (old.GetDouble(), now.GetDouble());
                if (Math.Abs(p1 - p2) > 1e-11 * Math.Max(Math.Abs(p1), Math.Abs(p2))) found.Add(new(at, old, now));
                break;
            case JsonValueKind.String:
                if (old.GetString() != now.GetString()) found.Add(new(at, old, now));
                break;
        }
    }
}
