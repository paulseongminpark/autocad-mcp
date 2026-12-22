namespace AutocadMcp.Host;

public static class Names
{
    const string Prefix = "ariadne.";

    public static string Of(string schema) => Prefix + schema;
}
