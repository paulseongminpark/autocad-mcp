namespace AutocadMcp.Ir;

public static class Names
{
    const string Written = "ariadne.";
    static readonly string[] Accepted = ["ariadne.", "autocad_mcp."];

    public static string Of(string name) => Written + name;

    public static bool Is(string? schema, string name) => schema is not null && Accepted.Any(p => schema == p + name);
}
