using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AutocadMcp.Ir;

public abstract record Expectation;

public sealed record Says(Regex Pattern, string[] Names, bool Required, string Locale) : Expectation;

public sealed record Counts(bool Unchanged, bool Increased) : Expectation;

public sealed record Tally(string[] Names) : Expectation;

public sealed record NewEntity : Expectation;

public sealed record Template(
    string Id,
    bool HeadlessSafe,
    string WriteMode,
    IReadOnlyList<(string Text, bool IsSlot)> Sequence,
    IReadOnlyDictionary<string, TemplateSlot> Slots,
    IReadOnlyList<Expectation> Expectations)
{
    public static Template Read(JsonObject source)
    {
        var id = (string?)source["template_id"] ?? throw TemplateRefusal.Registry("a template has no template_id");
        TemplateRefusal Broken(string why) => TemplateRefusal.Registry($"template '{id}' {why}");

        var mode = (string?)source["write_mode"]?["default"] ?? "read";
        string[] allowed = source["write_mode"]?["allowed"] is JsonArray listed ? [.. listed.Select(m => (string)m!)] : [];
        if (allowed.Any(m => m is not ("read" or "write_copy")) || !allowed.Contains(mode)) throw Broken("may only allow and default to read or write_copy");

        var slots = (source["slots"] as JsonObject ?? []).ToDictionary(s => s.Key, s => TemplateSlot.Read(s.Key, s.Value!.AsObject()), StringComparer.Ordinal);
        var sequence = (source["command_sequence"] as JsonArray ?? throw Broken("has no command_sequence")).Select(step =>
        {
            if ((string?)step?["slot"] is { } name) return slots.ContainsKey(name) ? (name, true) : throw Broken($"uses the undeclared slot '{name}'");
            var literal = (string?)step?["literal"] ?? throw Broken("has a step with neither literal nor slot");
            return literal.Any(char.IsControl) ? throw Broken("has a literal that is not one line") : (literal, false);
        }).ToArray();

        var expectations = (source["postconditions"] as JsonArray ?? []).Select(p => (string?)p!["kind"] switch
        {
            "regex_capture" => (Expectation)new Says(
                new Regex((string)p["pattern"]!, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)),
                [.. (p["bind"] as JsonArray ?? []).Select(n => (string)n!)],
                (bool?)p["required"] ?? false,
                (string)p["locale"]!),
            "entity_count_probe" => new Counts((bool?)p["expect_unchanged"] ?? false, (bool?)p["expect_increase"] ?? false),
            "tally" => new Tally([.. p["bind"]!.AsArray().Select(n => (string)n!)]),
            var other => throw Broken($"declares the unknown postcondition '{other}'")
        }).ToList();
        if ((bool?)source["makes_entity"] ?? false) expectations.Add(new NewEntity());

        return new(id, (bool?)source["headless_safe"] ?? false, mode, sequence, slots, expectations);
    }

    public (IReadOnlyList<string> Tokens, JsonObject Args) Render(JsonObject given, Func<string> copy)
    {
        var args = given.DeepClone().AsObject();
        var tokens = new List<string>();
        foreach (var (text, isSlot) in Sequence)
        {
            if (!isSlot)
            {
                tokens.Add(text);
                continue;
            }
            var slot = Slots[text];
            if (given.TryGetPropertyValue(text, out var value)) tokens.Add(slot.Token(value));
            else if (slot.Type is SlotType.Copy)
            {
                var path = copy();
                args[text] = path;
                tokens.Add($"\"{slot.Safe(path).Replace('\\', '/')}\"");
            }
            else if (slot.Default is not null) tokens.Add(slot.Token(slot.Default));
            else throw new TemplateRefusal("MISSING_ARG", $"slot '{text}' is required and has no default", new() { ["slot"] = text });
        }
        var extra = given.Select(a => a.Key).Where(k => !Sequence.Any(s => s.IsSlot && s.Text == k)).Order(StringComparer.Ordinal).ToArray();
        return extra.Length == 0 ? (tokens, args) : throw new TemplateRefusal("UNKNOWN_ARG", $"template '{Id}' has no slot {string.Join(", ", extra)}",
            new() { ["extra_args"] = new JsonArray([.. extra.Select(k => (JsonNode?)k)]) });
    }
}
