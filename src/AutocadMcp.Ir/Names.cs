namespace AutocadMcp.Ir;

public static class Names
{
    const string Written = "autocad_mcp.";
    static readonly string[] Accepted = ["ariadne.", "autocad_mcp."];

    public const string Anchor = "AUTOCAD_MCP_ANCHOR", OldAnchor = "ARIADNE_ANCHOR";

    public static string Of(string name) => Written + name;

    public static bool IsOld(string? schema) => schema?.StartsWith(Accepted[0], StringComparison.Ordinal) == true;

    public static bool Is(string? schema, string name) => schema is not null && Accepted.Any(p => schema == p + name);
}
