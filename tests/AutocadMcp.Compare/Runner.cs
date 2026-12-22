using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.RegularExpressions;
using AutocadMcp.Host;

namespace AutocadMcp.Compare;

enum Mode { Beside, Opened, Alone }

sealed record Side(string Folder, string Engine)
{
    public string Of(Case one) => $"{Folder}/{one.Id}";
}

sealed partial class Runner
{
    const int Lot = 60;
    readonly Consoles consoles;
    readonly SemaphoreSlim gate;
    readonly int jobs;
    readonly FileStream held;

    public Runner(string root, string work, int jobs)
    {
        (Root, this.jobs, gate) = (root, jobs, new(jobs));
        Work = Path.GetFullPath(work).Replace('\\', '/').TrimEnd('/');
        Directory.CreateDirectory($"{Work}/prebuilt/2027");
        held = new FileStream($"{Work}/lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        if (Directory.Exists($"{Work}/run")) Directory.Delete($"{Work}/run", true);
        consoles = new(new Home(Work, Work), jobs);
    }

    public string Root { get; }
    public string Work { get; }
    public string Plugin { get; } = AppContext.BaseDirectory.Replace('\\', '/').TrimEnd('/');
    public ConcurrentQueue<string> Deaths { get; } = new();

    [GeneratedRegex("Access Violation|치명적 오류|FATAL ERROR")]
    private static partial Regex Crash { get; }

    public Side Side(string name, string engine)
    {
        var folder = $"{Work}/run/{name}";
        Directory.CreateDirectory($"{folder}/engine");
        if (!File.Exists(Path.Combine(engine, "AutocadMcp.Engine.dll"))) throw new FileNotFoundException($"no AutocadMcp.Engine.dll in {engine}");
        foreach (var file in Directory.GetFiles(engine)) File.WriteAllBytes($"{folder}/engine/{Path.GetFileName(file)}", File.ReadAllBytes(file));
        return new(folder, $"{folder}/engine");
    }

    public string[] Loading(Side side, IEnumerable<string> then) =>
    [
        $"(setvar \"TRUSTEDPATHS\" \"{side.Engine};{Plugin}\")",
        $"(command \"_.NETLOAD\" \"{side.Engine}/AutocadMcp.Engine.dll\")",
        $"(command \"_.NETLOAD\" \"{Plugin}/AutocadMcp.Compare.Plugin.dll\")",
        .. then,
        "QUIT",
        "Y"
    ];

    public async Task<Played> Play(string name, string drawing, IReadOnlyList<string> lines, TimeSpan limit)
    {
        await gate.WaitAsync();
        try
        {
            var played = await consoles.Play(new(drawing, lines) { Limit = limit }, CancellationToken.None);
            if (played.ExitCode != 0 || Crash.IsMatch(played.Output))
                Deaths.Enqueue($"{name}: {(played.TimedOut ? $"no end after {limit.TotalSeconds:0} s" : $"exit {played.ExitCode}")}\n{played.Output[Math.Max(0, played.Output.Length - 800)..].Trim()}");
            return played;
        }
        finally { gate.Release(); }
    }

    public async Task Run(Side side, IReadOnlyList<Case> cases, Mode mode)
    {
        foreach (var one in cases)
        {
            var folder = side.Of(one);
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            Directory.CreateDirectory(folder);
            File.WriteAllText($"{folder}/order.json", one.Order(Root, folder));
        }
        if (mode == Mode.Opened && cases.Count > 0) CopyFixtures(side);
        var count = mode == Mode.Alone ? cases.Count : Math.Max(Math.Min(jobs, cases.Count), (cases.Count + Lot - 1) / Lot);
        var lots = cases.Index().GroupBy(c => c.Index % count, c => c.Item).Select(g => g.ToArray()).ToArray();
        await Task.WhenAll(lots.Select(lot => PastTheDead(side, lot, mode)));
    }

    async Task PastTheDead(Side side, Case[] lot, Mode mode)
    {
        for (var (rest, barren) = (lot, 0); rest.Length > 0 && barren < 3;)
        {
            await Batch(side, rest, mode);
            var unanswered = rest.SkipWhile(one => File.Exists($"{side.Of(one)}/state.json")).ToArray();
            barren = unanswered.Length > 0 && !File.Exists($"{side.Of(unanswered[0])}/answer.json") ? barren + 1 : 0;
            rest = [.. unanswered.Skip(1)];
        }
    }

    Task Batch(Side side, Case[] lot, Mode mode)
    {
        var lines = mode switch
        {
            Mode.Beside => [Listed(side, lot, one => one.Drawing), "COMPARE_CASES"],
            Mode.Alone => [Listed(side, lot, _ => ""), "COMPARE_CASES"],
            _ => lot.SelectMany(one => new[] { "COMPARE_KEEP", $"(command \"_.OPEN\" \"{Writable(side, one.Drawing)}\")", Listed(side, [one], _ => ""), "COMPARE_CASES" }).ToArray()
        };
        var name = $"{Path.GetFileName(side.Folder)} {lot[0].Id}{(lot.Length > 1 ? $" and {lot.Length - 1} more" : "")}";
        var drawing = mode == Mode.Alone ? lot[0].Drawing : Case.Fixture(Root, "blank");
        return Play(name, drawing, Loading(side, lines), TimeSpan.FromSeconds(150 + 2 * lot.Length));
    }

    static string Listed(Side side, Case[] cases, Func<Case, string> drawing) =>
        Listed($"{side.Of(cases[0])}/cases.list", cases.Select(one => $"{side.Of(one)}|{drawing(one)}"));

    public static string Listed(string list, IEnumerable<string> lines)
    {
        File.WriteAllLines(list, lines);
        return $"(setq COMPARE_LIST \"{list}\")";
    }

    void CopyFixtures(Side side)
    {
        var copies = Directory.CreateDirectory($"{side.Folder}/fixtures").FullName;
        foreach (var file in Directory.GetFiles(Case.Fixture(Root, "."))) File.WriteAllBytes(Path.Combine(copies, Path.GetFileName(file)), File.ReadAllBytes(file));
    }

    string Writable(Side side, string drawing)
    {
        var fixtures = $"{Case.Fixture(Root, ".")}/";
        return drawing.StartsWith(fixtures, StringComparison.OrdinalIgnoreCase) ? $"{side.Folder}/fixtures/{drawing[fixtures.Length..]}" : drawing;
    }
}
