using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AutocadMcp.Ir;

public sealed record PatchCondition(int Index, string Subject, string Op, JsonNode? Value, Probe Probe)
{
    const string ByType = "entity_count_by_type.";
    static readonly string[] Comparing = ["eq", "ne", "gt", "ge", "lt", "le"], Changing = ["delta_eq", "delta_ge"], Existing = ["exists", "not_exists"];

    static readonly SortedDictionary<string, string> Tables = new(StringComparer.Ordinal)
    {
        ["block_exists"] = "block_table_records", ["dimstyle_exists"] = "dim_styles", ["layer_exists"] = "layers", ["linetype_exists"] = "linetypes",
        ["textstyle_exists"] = "text_styles", ["ucs_exists"] = "ucs", ["view_exists"] = "views", ["vport_exists"] = "viewports"
    };

    public bool Compares => Changing.Contains(Op);
    bool AsksExistence => Existing.Contains(Op);

    public static PatchCondition? Read(JsonNode? given, int index, bool before, string field, Action<string> problem)
    {
        var at = $"{field}[{index}]";
        if (given is not JsonObject condition)
        {
            problem($"{at} must be an object");
            return null;
        }
        var (subject, op, value) = (Text(condition["subject"]), Text(condition["op"]), condition["value"]);
        var known = Comparing.Contains(op) || Changing.Contains(op) || Existing.Contains(op);
        if (string.IsNullOrWhiteSpace(subject)) problem($"{at}.subject is required");
        if (!known) problem($"{at}.op invalid: {Shown(condition["op"])}");
        if (string.IsNullOrWhiteSpace(subject) || !known) return null;
        if (Find(subject, op!, value, before, out var probe) is not { } fault) return new(index, subject, op!, value, probe);
        problem($"{at} cannot be evaluated: {fault}");
        return null;
    }

    public JsonObject Judge(IReadOnlyDictionary<Probe, Fact>? before, IReadOnlyDictionary<Probe, Fact>? now)
    {
        var record = new JsonObject { ["index"] = Index, ["subject"] = Subject, ["op"] = Op };
        if (Value is not null) record["value"] = Value.DeepClone();
        var (then, fact) = (before?[Probe], now?[Probe]);
        var missing = fact is null || Compares && then is null ? "no IR to compare with (inspect skipped or failed)" : fact.Missing ?? (Compares ? then!.Missing : null);
        if (missing is not null) return Close("not_evaluated", ("reason", missing));
        if (AsksExistence) return Close(fact!.Count > 0 == (Op == "exists"), ("expected", Op == "exists"), ("actual", fact.Count > 0));
        var wanted = Number(Value)!.Value;
        if (!Compares) return Close(Holds(fact!.Count, wanted), ("expected", Value!.DeepClone()), ("actual", fact.Count));
        var change = fact!.Count - then!.Count;
        return Close(Op == "delta_eq" ? change == wanted : change >= wanted, ("expected", Value!.DeepClone()), ("actual", change), ("before", then.Count), ("after", fact.Count));

        JsonObject Close(object verdict, params (string, JsonNode?)[] fields)
        {
            foreach (var (name, field) in fields) record[name] = field;
            record["status"] = verdict switch { true => "pass", false => "fail", _ => (string)verdict };
            return record;
        }
    }

    public static string? Describe(IEnumerable<JsonNode?> records, string status)
    {
        var parts = records.Where(r => Text(r!["status"]) == status).Select(r =>
            $"{string.Join(' ', new[] { r!["subject"], r["op"], r["value"] }.OfType<JsonNode>().Select(Plain))} ({(status == "not_evaluated" ? Plain(r["reason"]!) : $"actual {Plain(r["actual"]!)}")})").ToArray();
        return parts.Length == 0 ? null : string.Join("; ", parts);
    }

    bool Holds(double actual, double wanted) => Op switch
    {
        "eq" => actual == wanted, "ne" => actual != wanted, "gt" => actual > wanted, "ge" => actual >= wanted, "lt" => actual < wanted, _ => actual <= wanted
    };

    static string? Find(string subject, string op, JsonNode? value, bool before, out Probe probe)
    {
        var type = subject.StartsWith(ByType, StringComparison.Ordinal) ? subject[ByType.Length..].Trim() : "";
        probe = subject switch { "entity_count" => new("entities"), "block_count" => new("block_definitions"), _ when type.Length > 0 => new("entities", type.ToUpperInvariant()), _ => default };
        if (probe != default)
            return Changing.Contains(op) && before ? $"{subject} {op} compares after with before, and a precondition only has before"
                : !Existing.Contains(op) && Number(value) is null ? $"{subject} {op} needs a number, got {Shown(value)}" : null;
        var name = Text(value)?.Trim();
        if (subject == "handle_exists") probe = Probe.Handle(name ?? "");
        else if (Tables.TryGetValue(subject, out var table)) probe = new("symbol_tables." + table, (name ?? "").ToUpperInvariant());
        else return $"unknown subject '{subject}' (known: entity_count, {ByType}<TYPE>, block_count, handle_exists, {string.Join(", ", Tables.Keys)})";
        return !Existing.Contains(op) ? $"{subject} takes exists or not_exists, got {op}"
            : string.IsNullOrEmpty(name) ? $"{subject} needs the name or handle to look for in value, got {Shown(value)}" : null;
    }

    static double? Number(JsonNode? value) => value?.GetValueKind() is JsonValueKind.Number ? double.Parse(value.ToJsonString(), CultureInfo.InvariantCulture) : null;

    static string? Text(JsonNode? value) => value?.GetValueKind() is JsonValueKind.String ? value.GetValue<string>() : null;

    static string Plain(JsonNode value) => Text(value) ?? value.ToJsonString(Json.Tight);

    static string Shown(JsonNode? value) => value?.ToJsonString(Json.Tight) ?? "null";
}
