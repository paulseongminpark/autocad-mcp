namespace AutocadMcp.Host;

public sealed class RouterRefusal(string message) : Exception(message);

public sealed class RouterArguments
{
    sealed record Known(string Name, string Default = "", string[]? OneOf = null, bool Whole = false);

    static readonly Known[] All =
    [
        new("Action", "status", ["status", "select", "run", "explain", "run-native-batch", "run-native-write-batch"]),
        new("Intent", "auto"),
        new("Route"),
        new("InputPath"),
        new("InputPath2"),
        new("Out"),
        new("Script"),
        new("JobPath"),
        new("ExtractMode", "truth_chain", ["summary", "geometry_native", "objectdbx", "truth_chain"]),
        new("WriteMode", "", ["", "read", "write_copy", "write_original", "live_edit"]),
        new("HostMode", "auto", ["auto", "coreconsole", "full_autocad"]),
        new("Operation"),
        new("OpListPath"),
        new("JobListPath"),
        new("BatchTimeoutMs", "0", Whole: true),
        new("ScriptTimeoutMs", "120000", Whole: true),
        new("RouterHome"),
        new("ConfigPath"),
        new("PythonExe")
    ];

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
    public TimeSpan? BatchLimit => int.Parse(Text("BatchTimeoutMs")) is > 0 and var n ? TimeSpan.FromMilliseconds(n) : null;
    public TimeSpan ScriptLimit => TimeSpan.FromMilliseconds(int.Parse(Text("ScriptTimeoutMs")));
    public string RouterHome => Text("RouterHome");
    public string ConfigPath => Text("ConfigPath");
    public string PythonExe => Text("PythonExe");

    public string WriteMode => Text("WriteMode") is { Length: > 0 } asked ? asked : Intent.ToLowerInvariant() switch
    {
        "live_autocad" or "active_document" => "live_edit",
        "write_original" => "write_original",
        _ => "read"
    };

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
