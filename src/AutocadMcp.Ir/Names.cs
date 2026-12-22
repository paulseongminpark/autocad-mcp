namespace AutocadMcp.Ir;

public static class Names
{
    public const string Written = "autocad_mcp.", Old = "ariadne.";
    static readonly string[] Accepted = [Old, Written];

    public const string Anchor = "AUTOCAD_MCP_ANCHOR", OldAnchor = "ARIADNE_ANCHOR";

    public static string Of(string name) => Written + name;

    public static bool IsOld(string? schema) => schema?.StartsWith(Old, StringComparison.Ordinal) == true;

    public static bool Is(string? schema, string name) => schema is not null && Accepted.Any(p => schema == p + name);
}
