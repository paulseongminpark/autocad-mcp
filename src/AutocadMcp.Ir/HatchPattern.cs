using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AutocadMcp.Ir;

public sealed record HatchPattern(JsonObject Entity, string Name, string Text, string? Fault = null)
{
    public string File => Path.Combine(Digest.Of(Encoding.UTF8.GetBytes(Text))[..12], $"{Name}.pat");

    public static HatchPattern? Of(JsonObject args)
    {
        if (args["entity"] is not JsonObject entity || (entity["kind"] as JsonValue)?.ToString() != "hatch" || entity["pattern_definitions"] is not JsonArray { Count: > 0 } rows) return null;
        var name = ((entity["pattern_name"] as JsonValue)?.ToString() ?? "").Trim().ToUpperInvariant();
        if (name.Length == 0) return null;
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return new(entity, name, "", $"pattern_name '{name}' cannot be used as a file name");
        try { return new(entity, name, Write(entity, name, rows)); }
        catch (FormatException e) { return new(entity, name, "", e.Message); }
    }

    static string Write(JsonObject entity, string name, JsonArray rows)
    {
        var scale = Number(entity["pattern_scale"], "pattern_scale", 1);
        var divisor = scale > 0 && Number(entity["pattern_type"], "pattern_type", 1) <= 1 ? scale : 1;
        var (left, bottom) = Pair(rows[0], "base", 0);
        var text = new StringBuilder().Append('*').Append(name).Append('\n');
        foreach (var (i, row) in rows.Index())
        {
            var (x, y) = Pair(row, "base", i);
            var (dx, dy) = Pair(row, "offset", i);
            var angle = Number(row!["angle"], $"pattern_definitions[{i}].angle", 0);
            var (sin, cos) = Math.SinCos(angle);
            double[] numbers =
            [
                angle * 180 / Math.PI, (x - left) / divisor, (y - bottom) / divisor, (dx * cos + dy * sin) / divisor, (dy * cos - dx * sin) / divisor,
                .. Numbers(row["dashes"], $"pattern_definitions[{i}].dashes").Select(d => d / divisor)
            ];
            text.AppendJoin(", ", numbers.Select(Shown)).Append('\n');
        }
        return text.ToString();
    }

    static (double, double) Pair(JsonNode? row, string field, int index)
    {
        var at = $"pattern_definitions[{index}]";
        if (row is not JsonObject) throw new FormatException($"{at} must be an object");
        return Numbers(row[field], $"{at}.{field}") switch { [] => (0, 0), [var x, var y, ..] => (x, y), _ => throw new FormatException($"{at}.{field} needs two numbers") };
    }

    static double[] Numbers(JsonNode? given, string at) => given switch
    {
        null => [],
        JsonArray list => [.. list.Select(v => Number(v ?? throw new FormatException($"{at} must hold numbers"), at, 0))],
        _ => throw new FormatException($"{at} must be an array of numbers")
    };

    static double Number(JsonNode? given, string at, double standard) => given is null ? standard
        : given.GetValueKind() is JsonValueKind.Number ? double.Parse(given.ToJsonString(), CultureInfo.InvariantCulture) : throw new FormatException($"{at} must be a number");

    static string Shown(double value)
    {
        if (Math.Abs(value) < 1e-9) return "0";
        var text = value.ToString("F10", CultureInfo.InvariantCulture).TrimEnd('0').TrimEnd('.');
        return text is "-0" ? "0" : text;
    }
}
