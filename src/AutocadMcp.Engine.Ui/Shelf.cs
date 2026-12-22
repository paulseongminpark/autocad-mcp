using System.Text.Json;

namespace AutocadMcp.Engine.Ui;

sealed class Shelf<T>(string kind) where T : class
{
    readonly Dictionary<string, T> things = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyDictionary<string, T> All => things;

    public T this[string name] => things.TryGetValue(name, out var thing) ? thing
        : throw new OpError("NOT_FOUND", $"no {kind} named '{name}' was made here; {(things.Count == 0 ? "there are none" : $"there are {string.Join(", ", things.Keys)}")}");

    public T Add(string name, Func<T> make)
    {
        if (name.Length == 0) throw new OpError("INVALID_ARGUMENT", $"a {kind} needs a name");
        if (things.ContainsKey(name)) throw new OpError("ALREADY_EXISTS", $"a {kind} named '{name}' is already there");
        return things[name] = make();
    }

    public T Take(string name)
    {
        var thing = this[name];
        things.Remove(name);
        return thing;
    }
}

sealed class Choice(string text)
{
    public string Text => text;
    public int Chosen { get; private set; }
    public void Choose() => Chosen++;

    public static Choice[] From(string[]? texts) => [.. (texts ?? []).Select(t => new Choice(t))];
}

static class Pick
{
    public static T One<T>(string argument, string value) where T : struct, Enum =>
        Enum.TryParse<T>(value.Replace("_", ""), true, out var one) && Enum.IsDefined(one) ? one
            : throw new OpError("INVALID_ARGUMENT", $"{argument}: '{value}' is not one of {string.Join(", ", Enum.GetNames<T>().Select(Snake))}");

    public static string Name<T>(T value) where T : struct, Enum => string.Join(", ", value.ToString().Split(", ").Select(Snake));

    public static string Snake(string name) => JsonNamingPolicy.SnakeCaseLower.ConvertName(name);

    public static string NewFile(string path) => File.Exists(path) ? throw new OpError("OUTPUT_EXISTS", $"{path} exists; choose a new file") : Path.GetFullPath(path);

    public static string OldFile(string path) => File.Exists(path) ? Path.GetFullPath(path) : throw new OpError("FILE_NOT_FOUND", path);
}
