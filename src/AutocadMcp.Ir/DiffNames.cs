using System.Text.RegularExpressions;

namespace AutocadMcp.Ir;

static partial class DiffNames
{
    public static bool AreRenumbered(string? before, string? after) => Kind(before) is { } kind && kind == Kind(after);

    public static bool IsOfDimension(string name) => Kind(name) is ['D'] or ['D', '|', ..];

    static string? Kind(string? name) => name is not null && Unnamed().Match(name) is { Success: true } found ? found.Groups["kind"].Value : null;

    [GeneratedRegex(@"^\*(?<kind>[A-Z](\|.*?)?)\d+$")]
    private static partial Regex Unnamed();
}
