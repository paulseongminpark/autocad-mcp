using System.Reflection;

namespace AutocadMcp.Host;

public sealed class Home(string root, string? local = null)
{
    static Engines In(string root) => new Engines(AppContext.BaseDirectory) is { Newest: not null } own ? own : new(Path.Combine(root, "prebuilt"));
    readonly Lazy<Autocad> autocad = new(() => Autocad.Find(In(root)));
    readonly Lazy<Operations> operations = new(() => Operations.Load(Path.Combine(root, "config", "operations.json")));

    public static string Build { get; } = typeof(Home).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
    public static string Version => Build.Split('+')[0];
    public static string? Commit => Build.Split('+').ElementAtOrDefault(1);

    public string Root => root;
    public string Config => Path.Combine(root, "config");
    public string Registry => Path.Combine(root, "config", "operations.json");
    public string DiffSchema => Path.Combine(root, "schemas", "cad_diff.v1.schema.json");
    public string Runs => Setting("AUTOCAD_MCP_RUNS") ?? Path.Combine(root, "runs");
    public string Local { get; } = local ?? Setting("AUTOCAD_MCP_LOCAL") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "autocad-mcp");
    public Engines Engines { get; } = In(root);
    public Autocad Autocad => autocad.Value;
    public Operations Operations => operations.Value;

    public static string? Setting(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : null;

    public static Home Find()
    {
        if (Setting("AUTOCAD_MCP_HOME") is { } given) return new Home(Path.GetFullPath(given));
        for (var at = new DirectoryInfo(AppContext.BaseDirectory); at is not null; at = at.Parent)
            if (File.Exists(Path.Combine(at.FullName, "config", "operations.json"))) return new Home(at.FullName);
        return new Home(AppContext.BaseDirectory);
    }

    public string NewRun(string name)
    {
        var folder = Path.Combine(Runs, $"{name}_{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..6]}");
        Directory.CreateDirectory(folder);
        return folder;
    }
}
