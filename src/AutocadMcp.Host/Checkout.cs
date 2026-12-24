namespace AutocadMcp.Host;

public static class Checkout
{
    public static string? Revision(string root)
    {
        try { return Head(root); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public static async Task<bool?> Changed(string root, CancellationToken stop)
    {
        if (Revision(root) is null || Programs.Find("git") is not { } git) return null;
        var seen = await Programs.Run(git, ["--no-optional-locks", "-C", root, "status", "--porcelain", "--untracked-files=no"], TimeSpan.FromSeconds(10), stop);
        return seen.ExitCode == 0 ? seen.Output.Length > 0 : null;
    }

    static string? Head(string root)
    {
        var git = Path.Combine(root, ".git");
        if (File.Exists(git))
        {
            if (Line(git) is not { } link || !link.StartsWith("gitdir: ")) return null;
            git = Path.GetFullPath(link["gitdir: ".Length..], root);
        }
        if (Line(Path.Combine(git, "HEAD")) is not { } head) return null;
        if (!head.StartsWith("ref: ")) return Commit(head);
        var name = head["ref: ".Length..];
        var shared = Line(Path.Combine(git, "commondir")) is { } common ? Path.GetFullPath(common, git) : git;
        return Commit(Line(Path.Combine(git, name)) ?? Line(Path.Combine(shared, name)) ?? Packed(Path.Combine(shared, "packed-refs"), name));
    }

    static string? Line(string path) => File.Exists(path) ? File.ReadLines(path).FirstOrDefault()?.Trim() : null;

    static string? Packed(string path, string name) =>
        File.Exists(path) ? File.ReadLines(path).FirstOrDefault(l => l.EndsWith(" " + name, StringComparison.Ordinal))?.Split(' ')[0] : null;

    static string? Commit(string? text) => text is { Length: 40 or 64 } && text.All(char.IsAsciiHexDigitLower) ? text : null;
}
