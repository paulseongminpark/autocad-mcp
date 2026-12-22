using System.Text.Json;

namespace AutocadMcp.Ir;

public static partial class Check
{
    static string? Violation(JsonElement value, JsonElement rule, JsonElement root, string at)
    {
        if (Str(At(rule, "$ref")) is { } reference) rule = At(At(root, "$defs"), reference[(reference.LastIndexOf('/') + 1)..]);
        var where = at.Length == 0 ? "document" : at;
        var fits = Str(At(rule, "type")) switch
        {
            "object" => value.ValueKind is JsonValueKind.Object,
            "array" => value.ValueKind is JsonValueKind.Array,
            "string" => value.ValueKind is JsonValueKind.String,
            "integer" => value.ValueKind is JsonValueKind.Number && value.GetDouble() % 1 == 0,
            _ => true
        };
        if (!fits) return $"{where} is not of type '{Str(At(rule, "type"))}'";
        if (At(rule, "enum") is { ValueKind: JsonValueKind.Array } choices && !choices.EnumerateArray().Any(c => Str(c) == Str(value)))
            return $"{where} is not one of {choices.GetRawText()}";
        if (Int(At(rule, "minLength")) is { } length && value.ValueKind is JsonValueKind.String && value.GetString()!.Length < length)
            return $"{where} is too short";
        if (Int(At(rule, "minimum")) is { } least && value.ValueKind is JsonValueKind.Number && value.GetDouble() < least)
            return $"{where} is less than the minimum of {least}";
        if (value.ValueKind is JsonValueKind.Array && At(rule, "items") is { ValueKind: JsonValueKind.Object } items)
        {
            var index = 0;
            foreach (var item in value.EnumerateArray())
                if (Violation(item, items, root, $"{at}[{index++}]") is { } found) return found;
        }
        if (value.ValueKind is not JsonValueKind.Object) return null;
        if (At(rule, "required") is { ValueKind: JsonValueKind.Array } required)
            foreach (var name in required.EnumerateArray().Select(Str).OfType<string>())
                if (!value.TryGetProperty(name, out _)) return $"{where}: '{name}' is a required property";
        if (At(rule, "properties") is { ValueKind: JsonValueKind.Object } properties)
            foreach (var property in properties.EnumerateObject())
                if (value.TryGetProperty(property.Name, out var inner)
                    && Violation(inner, property.Value, root, at.Length == 0 ? property.Name : $"{at}.{property.Name}") is { } found)
                    return found;
        return null;
    }
}
