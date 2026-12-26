namespace AutocadMcp.Ir;

public static class Names
{
    public const string Written = "autocad_mcp.", Anchor = "AUTOCAD_MCP_ANCHOR";

    public static string Of(string name) => Written + name;

    public static string Maker(string? schema) => schema is null ? "" : schema[..(schema.IndexOf('.') + 1)];

    public static bool Is(string? schema, string name) => Maker(schema) is { Length: > 1 } maker && schema == maker + name;
}
