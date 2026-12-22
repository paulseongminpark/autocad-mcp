namespace AutocadMcp.Host;

public sealed class Home(string root)
{
    public string Root => root;
    public string Config => Path.Combine(root, "config");
    public string Runs => Environment.GetEnvironmentVariable("AUTOCAD_MCP_RUNS") ?? Path.Combine(root, "runs");
    public string Engine => Path.Combine(root, "prebuilt", "2027", "AutocadMcp.Engine.dll");

    public static Home Find()
    {
        if (Environment.GetEnvironmentVariable("AUTOCAD_MCP_HOME") is { Length: > 0 } given) return new Home(Path.GetFullPath(given));
        for (var at = new DirectoryInfo(AppContext.BaseDirectory); at is not null; at = at.Parent)
            if (File.Exists(Path.Combine(at.FullName, "config", "command_templates.json"))) return new Home(at.FullName);
        return new Home(AppContext.BaseDirectory);
    }

    public string NewRun(string name)
    {
        var folder = Path.Combine(Runs, $"{name}_{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..6]}");
        Directory.CreateDirectory(folder);
        return folder;
    }
}
