using System.Text.Json;
using System.Text.Json.Nodes;
using AutocadMcp.Ir;

namespace AutocadMcp.Host;

public sealed record PatchOptions(bool Batch, bool ReadBefore, bool ReadAfter, bool Resume, TimeSpan? Limit)
{
    static readonly string[] Known = ["enabled", "max_ops_per_batch", "pre_inspect", "post_inspect", "resume", "batch_timeout_ms"];

    public static PatchOptions Read(JsonObject? given, Patch patch)
    {
        var options = given ?? [];
        if (options.Select(o => o.Key).Except(Known).FirstOrDefault() is { } unknown) throw new BadCall($"batch has no option {unknown} (it has {string.Join(", ", Known)})");
        var batch = Flag("enabled", false);
        Whole("max_ops_per_batch");
        var (before, after, limit) = (Inspects("pre_inspect", patch.Before.Count > 0), Inspects("post_inspect", false), Whole("batch_timeout_ms"));
        return new(batch, !batch || before, !batch || after, Flag("resume", true), batch && limit > 0 ? TimeSpan.FromMilliseconds(limit) : null);

        bool Flag(string name, bool standard) => options[name] switch
        {
            null => standard,
            var v when v.GetValueKind() is JsonValueKind.True or JsonValueKind.False => v.GetValue<bool>(),
            _ => throw new BadCall($"batch.{name} must be true or false")
        };

        int Whole(string name) => options[name] switch
        {
            null => 0,
            JsonValue v when v.GetValueKind() is JsonValueKind.Number && v.TryGetValue(out int number) && number >= 0 => number,
            _ => throw new BadCall($"batch.{name} must be a whole number of 0 or more")
        };

        bool Inspects(string name, bool needed) => options[name]?.ToString() switch
        {
            null => needed,
            "skip" => false,
            "full" => true,
            _ => throw new BadCall($"batch.{name} must be skip or full")
        };
    }
}
