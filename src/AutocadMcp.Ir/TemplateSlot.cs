using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AutocadMcp.Ir;

public sealed class TemplateRefusal(string code, string message, JsonObject? details = null) : Exception(message)
{
    public string Code => code;
    public JsonObject Details { get; } = details ?? [];

    public static TemplateRefusal Registry(string message) => new("INVALID_TEMPLATE_REGISTRY", message);
}

public enum SlotType { Choice, Whole, Number, Point, Name, Handle, Copy }

public sealed partial record TemplateSlot(string Name, SlotType Type, string[] Values, double Min, double Max, JsonNode? Default)
{
    const double Unbounded = 1e12;

    public static TemplateSlot Read(string name, JsonObject shape)
    {
        var type = (string?)shape["type"] switch
        {
            "enum" => SlotType.Choice,
            "int_range" => SlotType.Whole,
            "float_range" => SlotType.Number,
            "point2" => SlotType.Point,
            "name_token" => SlotType.Name,
            "handle" => SlotType.Handle,
            "staged_path" => SlotType.Copy,
            var other => throw TemplateRefusal.Registry($"slot '{name}' declares unknown type '{other}'")
        };
        string[] values = shape["values"] is JsonArray listed ? [.. listed.Select(v => (string)v!)] : [];
        var (min, max) = ((double?)shape["min"], (double?)shape["max"]);
        if (type is SlotType.Choice && (values.Length == 0 || values.Any(v => v.Any(char.IsControl)))) throw TemplateRefusal.Registry($"slot '{name}' needs a list of one-line values");
        if (type is SlotType.Whole or SlotType.Number && (min is null || max is null)) throw TemplateRefusal.Registry($"slot '{name}' needs min and max");
        return new(name, type, values, min ?? -Unbounded, max ?? Unbounded, shape["default"]);
    }

    public string Token(JsonNode? value) => Type switch
    {
        SlotType.Choice => "_" + Choice(Text(value)),
        SlotType.Whole => Whole(value),
        SlotType.Number => Real(Number(value)),
        SlotType.Point => Point(Text(value)),
        SlotType.Name => Symbol().IsMatch(Text(value)) ? Text(value) : throw Invalid($"value {Shown(value)} is not a name of letters, digits, - and _"),
        SlotType.Handle => Entity().IsMatch(Text(value)) ? $"(handent \"{Text(value)}\")" : throw Invalid($"value {Shown(value)} is not an entity handle"),
        _ => throw Invalid("is filled by the engine with this run's copy; do not give it")
    };

    public string Safe(string text)
    {
        var control = text.Any(char.IsControl);
        return control || text.AsSpan().IndexOfAny("'\"();") >= 0
            ? throw new TemplateRefusal("INJECTION_REJECTED", $"slot '{Name}' contains {(control ? "a control character" : "a forbidden character (quote/semicolon/paren)")}", Where())
            : text;
    }

    string Choice(string text) => Values.Contains(text, StringComparer.Ordinal) ? text : throw Invalid($"value '{text}' is not one of {string.Join(", ", Values)}");

    string Text(JsonNode? value) => value?.GetValueKind() is JsonValueKind.String ? Safe(value.GetValue<string>()) : throw Invalid($"value {Shown(value)} must be a string");

    string Whole(JsonNode? value)
    {
        if (value?.GetValueKind() is JsonValueKind.String && !Integer().IsMatch(Safe(value.GetValue<string>()))) throw Invalid($"value {Shown(value)} is not a whole number");
        var number = Number(value);
        return number == Math.Floor(number) ? ((long)number).ToString(CultureInfo.InvariantCulture) : throw Invalid($"value {Shown(value)} is not a whole number");
    }

    double Number(JsonNode? value)
    {
        var text = value?.GetValueKind() switch
        {
            JsonValueKind.Number => value.ToJsonString(),
            JsonValueKind.String => Safe(value.GetValue<string>()),
            _ => null
        };
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)) throw Invalid($"value {Shown(value)} is not a number");
        return number >= Min && number <= Max ? number : throw Invalid($"value {Shown(value)} is out of range [{Min.ToString(CultureInfo.InvariantCulture)}, {Max.ToString(CultureInfo.InvariantCulture)}]");
    }

    string Point(string text) => text.Split(',') is [var x, var y]
        ? $"{Real(Number(JsonValue.Create(x)))},{Real(Number(JsonValue.Create(y)))}"
        : throw Invalid($"value '{text}' is not an 'x,y' point");

    static string Real(double number)
    {
        var text = number.ToString(CultureInfo.InvariantCulture).ToLowerInvariant();
        return text.Contains('.') || text.Contains('e') ? text : text + ".0";
    }

    static string Shown(JsonNode? value) => value?.ToJsonString(Json.Tight) ?? "null";

    TemplateRefusal Invalid(string why) => new("VALIDATION_ERROR", $"slot '{Name}' {why}", Where());

    JsonObject Where() => new() { ["slot"] = Name };

    [GeneratedRegex(@"^\s*[+-]?[0-9]+\s*$")]
    private static partial Regex Integer();

    [GeneratedRegex(@"\A[\p{L}\p{N}_-]{1,255}\z")]
    private static partial Regex Symbol();

    [GeneratedRegex(@"\A[0-9A-Fa-f]{1,16}\z")]
    private static partial Regex Entity();
}
