using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AutocadMcp.Ir;

public sealed record Verdict(JsonArray Postconditions, string? Code = null, string? Message = null, bool Waiting = false);

public static partial class TemplateConsole
{
    sealed record Probe(long Entities, ulong Last, int Active, string Locale);

    public static IReadOnlyList<string> Script(IReadOnlyList<string> tokens, string mark)
    {
        var probe = $$"""((lambda (/ s e) (setq s (ssget "_X" '((410 . "Model"))) e (entlast)) (princ (strcat "\n{{mark}}:" (itoa (if s (sslength s) 0)) ":" (if e (cdr (assoc 5 (entget e))) "0") ":" (itoa (getvar "CMDACTIVE")) ":" (getvar "LOCALE") ":")) (princ)))""";
        return ["""(setvar "CMDECHO" 1)""", probe, .. tokens, probe, "_.QSAVE", "_.QUIT"];
    }

    public static Verdict Judge(Template template, string output, string mark)
    {
        var said = Regex.Matches(output, Regex.Escape(mark) + @":([0-9]+):([0-9A-F]+):([0-9]+):([^:\r\n]*):");
        var probes = said
            .Select(m => new Probe(long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), ulong.Parse(m.Groups[2].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture), m.Groups[4].Value))
            .ToArray();
        var before = probes.Length > 0 ? probes[0] : null;
        var after = probes.Length > 1 ? probes[^1] : null;
        var locale = (after ?? before)?.Locale;

        var results = new JsonArray();
        var failures = new List<string>();
        foreach (var expectation in template.Expectations)
            switch (expectation)
            {
                case Says says:
                    var found = says.Pattern.Match(output);
                    var result = new JsonObject { ["kind"] = "regex_capture", ["matched"] = found.Success };
                    if (found.Success) result["values"] = new JsonObject(says.Names.Select((name, i) => KeyValuePair.Create(name, (JsonNode?)found.Groups[i + 1].Value)));
                    else result["pattern"] = says.Pattern.ToString();
                    result["written_for_locale"] = says.Locale;
                    result["console_locale"] = locale;
                    results.Add((JsonNode)result);
                    if (!found.Success && says.Required)
                        failures.Add(locale is null || locale == says.Locale ? "the expected console message is missing"
                            : $"the expected console message is written for a {says.Locale} AutoCAD and this one is {locale}");
                    break;
                case Tally tally:
                    var numbers = Tallied(said.Count > 1 ? output[(said[0].Index + said[0].Length)..said[^1].Index] : "", mark, tally.Names.Length);
                    results.Add((JsonNode)new JsonObject
                    {
                        ["kind"] = "tally",
                        ["matched"] = numbers is not null,
                        ["values"] = numbers is null ? null : new JsonObject(tally.Names.Zip(numbers, (name, number) => KeyValuePair.Create(name, (JsonNode?)number)))
                    });
                    if (numbers is null) failures.Add($"the command did not tell {string.Join(" and ", tally.Names)}");
                    break;
                case Counts counts:
                    var counted = new JsonObject { ["kind"] = "entity_count_probe", ["before"] = before?.Entities, ["after"] = after?.Entities };
                    if (counts.Unchanged) Expect(counted, "unchanged", before is not null && before.Entities == after?.Entities, "the number of model space entities changed or was not read");
                    if (counts.Increased) Expect(counted, "increased", before is not null && after?.Entities > before.Entities, "the number of model space entities did not grow");
                    results.Add((JsonNode)counted);
                    break;
                case NewEntity:
                    var made = new JsonObject { ["kind"] = "new_entity", ["before"] = before?.Last.ToString("X"), ["after"] = after?.Last.ToString("X") };
                    Expect(made, "created", before is not null && after?.Last > before.Last, "the command created no entity");
                    results.Add((JsonNode)made);
                    break;
            }

        void Expect(JsonObject into, string key, bool holds, string otherwise)
        {
            into[key] = holds;
            if (!holds) failures.Add(otherwise);
        }

        if (Unknown().Match(output) is { Success: true } unknown)
            return new(results, "UNKNOWN_COMMAND", $"AutoCAD did not know the command '{unknown.Groups[1].Value}', so the template did not run as written");
        if (after is null || (after.Active & 3) != 0)
            return new(results, "COMMAND_INCOMPLETE", "the command was still waiting for input when the template ran out of answers", after is not null);
        return failures.Count == 0 ? new(results) : new(results, "POSTCONDITION_FAILED", $"one or more required postconditions did not confirm: {string.Join("; ", failures)}");
    }

    static string[]? Tallied(string output, string mark, int many)
    {
        var last = output.Split('\n').Where(line => !line.Contains(mark, StringComparison.Ordinal))
            .Select(line => Number().Matches(line).Select(m => m.Value).ToArray()).LastOrDefault(numbers => numbers.Length == many);
        return last is not null && last.Zip(last.Skip(1)).All(p => double.Parse(p.First, CultureInfo.InvariantCulture) >= double.Parse(p.Second, CultureInfo.InvariantCulture)) ? last : null;
    }

    [GeneratedRegex("[0-9]+")]
    private static partial Regex Number();

    [GeneratedRegex("""^[^"“”\r\n]*["“]([^"“”\r\n]*)["”][^"“”\r\n]*F1(?![0-9])""", RegexOptions.Multiline)]
    private static partial Regex Unknown();
}
