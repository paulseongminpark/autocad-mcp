namespace AutocadMcp.Host;

public sealed class RouterRefusal(string message) : Exception(message);

public sealed class RouterArguments
{
    sealed record Known(string Name, string Help, string Default = "", string[]? OneOf = null, bool Whole = false)
    {
        public string Told => string.Concat(Help, OneOf is null ? "" : ": " + string.Join(", ", OneOf.Where(v => v.Length > 0)), Default.Length > 0 && !Whole ? $" ({Default} when left out)" : "");
    }

    static readonly Known[] All =
    [
        new("Action", "what to do", "status", ["status", "select", "run", "explain", "run-native-batch", "run-native-write-batch"]),
        new("Intent", "what the work is about, for example dwg, write_original, active_document, dxf, ifc, step, mesh or pdf", "auto"),
        new("Route", "the engine to use instead of the one the intent leads to; -Action status lists them"),
        new("InputPath", "the file to work on"),
        new("InputPath2", "the second image, for raster"),
        new("Out", "the folder for the answers, or the file to write for parametric"),
        new("Script", "an AutoCAD script to run on the drawing"),
        new("JobPath", "a JSON file with one operation and its arguments: {\"operation\": ..., \"args\": {...}}"),
        new("ExtractMode", "accepted as before and repeated in the answer; every value reads the same", "truth_chain", ["summary", "geometry_native", "objectdbx", "truth_chain"]),
        new("WriteMode", "what happens to the result; read unless the intent says otherwise", "", ["", "read", "write_copy", "write_original", "live_edit"]),
        new("HostMode", "full_autocad works in the open AutoCAD window, the others in a console", "auto", ["auto", "coreconsole", "full_autocad"]),
        new("Operation", "one operation without arguments, for example inspect.layers; with -Action explain, its record"),
        new("OpListPath", "a JSON file with the operations for run-native-batch"),
        new("JobListPath", "a JSON file with the jobs for run-native-write-batch"),
        new("BatchTimeoutMs", "how long a batch may take, in milliseconds", "0", Whole: true),
        new("ScriptTimeoutMs", "how long a script may take, in milliseconds; 2 minutes on a copy and 40 on the original when left out", "0", Whole: true),
        new("RouterHome", "another checkout of autocad-mcp to work from"),
        new("ConfigPath", "another file in place of config/autocad_router_capabilities.json"),
        new("PythonExe", "the Python for files that are not drawings")
    ];

    public static string Describe() => $"usage: autocad-mcp router [-Action <action>] [-<Name> <value>]...\n{Host.Help.Rows(All.Select(k => ("-" + k.Name, k.Told)))}";

    readonly Dictionary<Known, string> given = [];

    public string Action => Text("Action");
    public string Intent => Text("Intent");
    public string Route => Text("Route");
    public string InputPath => Text("InputPath");
    public string InputPath2 => Text("InputPath2");
    public string Out => Text("Out");
    public string Script => Text("Script");
    public string JobPath => Text("JobPath");
    public string ExtractMode => Text("ExtractMode");
    public string HostMode => Text("HostMode");
    public string Operation => Text("Operation");
    public string OpListPath => Text("OpListPath");
    public string JobListPath => Text("JobListPath");
    public TimeSpan? BatchLimit => Limit("BatchTimeoutMs");
    public TimeSpan? ScriptLimit => Limit("ScriptTimeoutMs");
    public string RouterHome => Text("RouterHome");
    public string ConfigPath => Text("ConfigPath");
    public string PythonExe => Text("PythonExe");

    public bool HasJob => JobPath.Length > 0 || Operation.Length > 0;

    public bool ScriptInWindow => HostMode == "full_autocad" || WriteMode == "live_edit";

    public bool JobInWindow(bool changes) => HostMode == "full_autocad" || HostMode == "auto" && NamesTheWindow && (!changes || WriteMode == "live_edit");

    public string WriteMode => Text("WriteMode") is { Length: > 0 } asked ? asked : Intent.ToLowerInvariant() switch
    {
        _ when NamesTheWindow => HostMode == "coreconsole" ? "write_copy" : "live_edit",
        "write_original" => "write_original",
        _ => HostMode == "full_autocad" && !HasJob ? "live_edit" : "read"
    };

    bool NamesTheWindow => Intent.ToLowerInvariant() is "live_autocad" or "active_document";

    public RouterArguments(string[] args)
    {
        var loose = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            if (!IsName(args[i])) { loose.Add(args[i]); continue; }
            var colon = args[i].IndexOf(':');
            var known = Find(colon < 0 ? args[i][1..] : args[i][1..colon]);
            var attached = colon >= 0 && colon < args[i].Length - 1;
            Give(known, attached ? args[i][(colon + 1)..] : i + 1 < args.Length && !IsKnown(args[i + 1]) ? args[++i] : "");
        }
        var free = All.Where(k => !given.ContainsKey(k)).ToArray();
        if (loose.Count > free.Length) throw new RouterRefusal($"A positional parameter cannot be found that accepts argument '{loose[free.Length]}'.");
        foreach (var (known, value) in free.Zip(loose)) Give(known, value);
    }

    TimeSpan? Limit(string name) => int.Parse(Text(name)) is > 0 and var n ? TimeSpan.FromMilliseconds(n) : null;

    string Text(string name)
    {
        var known = All.First(k => k.Name == name);
        return given.GetValueOrDefault(known, known.Default);
    }

    void Give(Known known, string value)
    {
        if (string.IsNullOrWhiteSpace(value) && known.OneOf is null && !known.Whole) value = "";
        if (known.OneOf is { } set)
            value = set.FirstOrDefault(v => v.Equals(value, StringComparison.OrdinalIgnoreCase))
                ?? throw new RouterRefusal($"Cannot validate argument on parameter '{known.Name}'. The argument \"{value}\" does not belong to the set \"{string.Join(",", set)}\".");
        if (known.Whole && !int.TryParse(value, out _)) throw new RouterRefusal($"Cannot process argument transformation on parameter '{known.Name}'. \"{value}\" is not a whole number.");
        if (!given.TryAdd(known, value)) throw new RouterRefusal($"Parameter '{known.Name}' is specified more than once.");
    }

    static bool IsName(string text) => text.Length > 1 && text[0] == '-' && char.IsAsciiLetter(text[1]);

    static bool IsKnown(string text) => IsName(text) && All.Any(k => text.AsSpan(1).TrimEnd(':').Equals(k.Name, StringComparison.OrdinalIgnoreCase));

    static Known Find(string name)
    {
        var close = All.Where(k => k.Name.StartsWith(name, StringComparison.OrdinalIgnoreCase)).ToArray();
        return close.FirstOrDefault(k => k.Name.Length == name.Length) ?? close switch
        {
            [var only] => only,
            [] => throw new RouterRefusal($"A parameter cannot be found that matches parameter name '{name}'."),
            _ => throw new RouterRefusal($"Parameter name '{name}' is ambiguous. Possible matches: {string.Join(", ", close.Select(k => "-" + k.Name))}.")
        };
    }
}
