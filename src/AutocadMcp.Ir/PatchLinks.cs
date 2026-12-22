using System.Text.Json;
using System.Text.Json.Nodes;

namespace AutocadMcp.Ir;

sealed class PatchLinks(List<PatchStep> steps, Action<string> problem)
{
    const string Ask = "$handle", Step = "$step";

    readonly List<JsonObject> links = [];
    readonly Dictionary<string, List<PatchStep>> byId = steps.Where(s => s.Id is not null).GroupBy(s => s.Id!).ToDictionary(g => g.Key, g => g.ToList());

    public void Shift(int by)
    {
        foreach (var link in links) link[Step] = (int)link[Step]! + by;
    }

    public PatchLinks Tie()
    {
        var made = new Dictionary<string, PatchStep>();
        foreach (var step in steps)
        {
            if (step.Op?.RelinksHatches() is true) Relink(step, made);
            Follow(step, step.Sent, $"operations[{step.Index}].args");
            if (step is { Source: { } source, Op.Made: not null }) made[Probe.Bare(source)] = step;
        }
        return this;
    }

    void Follow(PatchStep step, JsonNode? node, string at)
    {
        if (node is JsonObject body)
            foreach (var name in body.Select(p => p.Key).ToArray())
                if (body[name] is JsonObject asked && asked.ContainsKey(Ask)) body[name] = Resolve(step, asked, $"{at}.{name}");
                else Follow(step, body[name], $"{at}.{name}");
        if (node is JsonArray list)
            for (var i = 0; i < list.Count; i++)
                if (list[i] is JsonObject asked && asked.ContainsKey(Ask)) list[i] = Resolve(step, asked, $"{at}[{i}]");
                else Follow(step, list[i], $"{at}[{i}]");
    }

    JsonNode? Resolve(PatchStep step, JsonObject asked, string at)
    {
        var id = asked[Ask]?.GetValueKind() is JsonValueKind.String ? asked[Ask]!.GetValue<string>() : null;
        var fault = asked.Count > 1 || id is null ? $"must be {{\"{Ask}\": \"<step_id of an earlier operation>\"}}"
            : !byId.TryGetValue(id, out var found) ? $"asks for the handle of step '{id}', and no operation has that step_id"
            : found.Count > 1 ? $"asks for the handle of step '{id}', and operations {string.Join(", ", found.Select(s => s.Index))} share that step_id"
            : found[0].Index >= step.Index ? $"asks for the handle of step '{id}', which does not run before it"
            : found[0].Op?.Made is null ? $"asks for the handle of step '{id}', and {found[0].Name} makes no entity" : null;
        if (fault is null) return Link(byId[id!][0]);
        problem($"{at} {fault}");
        return null;
    }

    void Relink(PatchStep step, Dictionary<string, PatchStep> made)
    {
        var lost = new SortedSet<string>(StringComparer.Ordinal);
        if (step.Sent["hatch_handle"] is { } hatch) step.Sent["hatch_handle"] = Rebuilt(hatch);
        if (step.Sent["loops_source_handles"] is JsonArray loops)
            foreach (var loop in loops.OfType<JsonArray>())
                for (var i = 0; i < loop.Count; i++) loop[i] = Rebuilt(loop[i]);
        if (lost.Count > 0)
            problem($"operations[{step.Index}]: ASSOC_RELINK_UNRESOLVED: no earlier operation rebuilds {string.Join(", ", lost)} (an operation names what it rebuilds in source.handle)");

        JsonNode? Rebuilt(JsonNode? old)
        {
            if (old?.GetValueKind() is not JsonValueKind.String) return old?.DeepClone();
            if (made.TryGetValue(Probe.Bare(old.GetValue<string>()), out var maker)) return Link(maker);
            lost.Add(old.GetValue<string>());
            return old.DeepClone();
        }
    }

    JsonObject Link(PatchStep maker)
    {
        var link = new JsonObject { [Step] = maker.Position, ["at"] = maker.Op!.Made };
        links.Add(link);
        return link;
    }
}
