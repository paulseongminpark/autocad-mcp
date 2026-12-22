namespace AutocadMcp.Tests;

static class Repository
{
    public static string Root { get; } = Find(new DirectoryInfo(AppContext.BaseDirectory));

    public static string At(params ReadOnlySpan<string> parts) => Path.Combine([Root, .. parts]);

    public static string Data(params ReadOnlySpan<string> parts) => Path.Combine([Root, "tests", "AutocadMcp.Tests", "data", .. parts]);

    static string Find(DirectoryInfo at) => File.Exists(Path.Combine(at.FullName, "autocad-mcp.slnx")) ? at.FullName : Find(at.Parent ?? throw new DirectoryNotFoundException("autocad-mcp.slnx"));
}
