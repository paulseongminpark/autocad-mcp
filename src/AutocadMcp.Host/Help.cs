namespace AutocadMcp.Host;

public static class Help
{
    public static string? For(string[] args) => args switch
    {
        ["--version"] => $"autocad-mcp {Home.Build}",
        ["help"] => Everything(),
        [var only] when Asks(only) => Everything(),
        ["help", .. var names] => About(names),
        [.. var names, var last] when Asks(last) => About(names),
        _ => null
    };

    static bool Asks(string word) => word is "--help" or "-h" or "-?" or "/?";

    static string? About(string[] names) => names switch
    {
        ["serve"] => "usage: autocad-mcp serve\n  MCP server on standard input and output",
        ["router", ..] => RouterArguments.Describe(),
        ["call"] => $"usage: autocad-mcp call <tool> <json | @file | ->\n{Rows(Tools.All.Select(t => (t.Name, t.Summary)))}",
        ["call", var name, ..] => Tools.Find(name) is { } tool ? $"usage: autocad-mcp call {name} <json | @file | ->\n  {tool.Summary}\n{Rows(tool.Args.Select(a => ($"  {a.Name}", a.Required ? $"{a.Help} (required)" : a.Help)))}" : null,
        [var first, .. var more] when Verbs.All.Where(v => v.Name.Split(' ')[0] == first && (more.Length == 0 || !v.Name.Contains(' ') || v.Name.EndsWith(" " + more[0]))).ToArray() is { Length: > 0 } verbs => string.Join("\n\n", verbs.Select(v => v.Describe())),
        _ => null
    };

    public static string Rows(IEnumerable<(string Name, string Told)> rows) => string.Join('\n', rows.Select(r => $"  {r.Name,-20} {r.Told}".TrimEnd()));

    public static string Everything() => $"""
        usage: autocad-mcp <command> [options]

        {Rows([
            ("serve", "MCP server on standard input and output"),
            ("router", "files that are not drawings, scripts, and changes to an original or to an open window: router --help"),
            ("call", "call any tool: call <tool> <json | @file | ->"),
            ("", "every command below also takes its arguments as one JSON object: <command> <@file | ->"),
            ("", "and tells its options: <command> --help"),
            .. Verbs.All.Select(v => (v.Name, v.Help))])}
        """;
}
