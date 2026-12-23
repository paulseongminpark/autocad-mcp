using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using System.Text.RegularExpressions;
using AutocadMcp.Host;

namespace AutocadMcp.Compare;

enum Mode { Beside, Opened, Alone, Window }

sealed record Side(string Folder, string Engine, string Plugin, Consoles Consoles, Installation Autocad)
{
    public string Of(Case one) => $"{Folder}/{one.Id}";
}

sealed partial class Runner
{
    const int Lot = 60;
    static readonly TimeSpan CaseInWindow = TimeSpan.FromSeconds(60);
    readonly SemaphoreSlim gate, screen = new(1);
    readonly int jobs;
    readonly FileStream held;

    public Runner(string root, string work, int jobs)
    {
        (Root, this.jobs, gate) = (root, jobs, new(jobs));
        Work = Path.GetFullPath(work).Replace('\\', '/').TrimEnd('/');
        Directory.CreateDirectory(Work);
        held = new FileStream($"{Work}/lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        if (Directory.Exists($"{Work}/run")) Directory.Delete($"{Work}/run", true);
    }

    public string Root { get; }
    public string Work { get; }
    public ConcurrentQueue<string> Deaths { get; } = new();

    [GeneratedRegex("Access Violation|치명적 오류|FATAL ERROR")]
    private static partial Regex Crash { get; }

    public Side Side(string name, string engine)
    {
        var folder = $"{Work}/run/{name}";
        Directory.CreateDirectory($"{folder}/engine");
        if (!File.Exists(Path.Combine(engine, "AutocadMcp.Engine.dll"))) throw new FileNotFoundException($"no AutocadMcp.Engine.dll in {engine}");
        foreach (var file in Directory.GetFiles(engine)) File.WriteAllBytes($"{folder}/engine/{Path.GetFileName(file)}", File.ReadAllBytes(file));
        var year = Year(engine);
        var home = new Home($"{Work}/{year}", Work);
        Directory.CreateDirectory($"{home.Root}/prebuilt/{year}");
        return new(folder, $"{folder}/engine", Plugin(home, year), new(home, jobs), home.Autocad.At);
    }

    static string Year(string engine)
    {
        using var image = new PEReader(File.OpenRead(Path.Combine(engine, "AutocadMcp.Engine.dll")));
        var types = image.GetMetadataReader();
        var release = types.AssemblyReferences.Select(types.GetAssemblyReference).First(r => types.GetString(r.Name).Equals("acdbmgd", StringComparison.OrdinalIgnoreCase)).Version;
        return Installation.EngineOf(release) ?? throw new NotSupportedException($"{engine} was built for AutoCAD R{release.ToString(2)}");
    }

    string Plugin(Home home, string year)
    {
        var project = $"{Root.Replace('\\', '/')}/tests/AutocadMcp.Compare.Plugin";
        using var build = Process.Start("dotnet", ["build", project, "-c", "Release", "-v", "q", "-nologo", $"-p:AcadDir={home.Autocad.At.Folder.TrimEnd('\\')}"]);
        build.WaitForExit();
        return build.ExitCode == 0 ? $"{project}/bin/{year}" : throw new InvalidOperationException($"the plugin did not build for {home.Autocad.At.Name}, exit {build.ExitCode}");
    }

    public static int ClosedTooEarly(Side side, IEnumerable<string> folders)
    {
        var told = folders.Select(folder => $"{folder}/left.txt").Where(File.Exists).ToArray();
        foreach (var file in told) Console.WriteLine($"CLOSED BEFORE A COMMAND ENDED {Path.GetRelativePath(side.Folder, Path.GetDirectoryName(file)!)}: {string.Join("; ", File.ReadLines(file))}");
        return told.Length;
    }

    public string[] Loading(Side side, IEnumerable<string> then) => [.. Loaded(side), .. then, "QUIT", "Y"];

    static string[] Loaded(Side side) =>
    [
        $"(setvar \"TRUSTEDPATHS\" \"{side.Engine};{side.Plugin}\")",
        $"(command \"_.NETLOAD\" \"{side.Engine}/AutocadMcp.Engine.dll\")",
        $"(command \"_.NETLOAD\" \"{side.Plugin}/AutocadMcp.Compare.Plugin.dll\")"
    ];

    public async Task<Played> Play(Side side, string name, string drawing, IReadOnlyList<string> lines, TimeSpan limit)
    {
        await gate.WaitAsync();
        try
        {
            var played = await side.Consoles.Play(new(drawing, lines) { Limit = limit }, CancellationToken.None);
            if (played.ExitCode != 0 || Crash.IsMatch(played.Output))
                Died(name, played.TimedOut ? $"no end after {limit.TotalSeconds:0} s" : $"exit {played.ExitCode}", played);
            return played;
        }
        finally { gate.Release(); }
    }

    void Died(string name, string how, Played played) => Deaths.Enqueue($"{name}: {how}\n{played.Output[Math.Max(0, played.Output.Length - 800)..].Trim()}");

    public async Task Run(Side side, IReadOnlyList<Case> cases, Mode mode)
    {
        foreach (var one in cases)
        {
            var folder = side.Of(one);
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            Directory.CreateDirectory(folder);
            File.WriteAllText($"{folder}/order.json", one.Order(mode == Mode.Window ? $"{side.Folder}/fixtures" : Case.Fixture(Root, "."), folder));
        }
        if (cases.Count == 0) return;
        if (mode is Mode.Opened or Mode.Window) CopyFixtures(side);
        if (mode == Mode.Window) { await InWindows(side, [.. cases]); return; }
        var count = mode == Mode.Alone ? cases.Count : Math.Max(Math.Min(jobs, cases.Count), (cases.Count + Lot - 1) / Lot);
        var lots = cases.Index().GroupBy(c => c.Index % count, c => c.Item).Select(g => g.ToArray()).ToArray();
        await Task.WhenAll(lots.Select(lot => PastTheDead(side, lot, mode)));
    }

    async Task PastTheDead(Side side, Case[] lot, Mode mode)
    {
        for (var (rest, barren) = (lot, 0); rest.Length > 0 && barren < 3;)
        {
            var played = await Batch(side, rest, mode);
            var unanswered = rest.SkipWhile(one => File.Exists($"{side.Of(one)}/state.json") || File.Exists($"{side.Of(one)}/failure.txt")).ToArray();
            foreach (var failed in rest.Except(unanswered).Where(one => File.Exists($"{side.Of(one)}/failure.txt"))) Deaths.Enqueue($"{Path.GetFileName(side.Folder)} {failed.Id}: {File.ReadAllText($"{side.Of(failed)}/failure.txt")}");
            var silent = unanswered.Length > 0 && !File.Exists($"{side.Of(unanswered[0])}/answer.json");
            if (silent && played.ExitCode == 0) Died($"{Path.GetFileName(side.Folder)} {unanswered[0].Id}", "no answer", played);
            barren = silent ? barren + 1 : 0;
            rest = [.. unanswered.Skip(1)];
        }
    }

    Task<Played> Batch(Side side, Case[] lot, Mode mode)
    {
        var lines = mode switch
        {
            Mode.Beside => [Listed(side, lot, one => one.Drawing), "COMPARE_CASES"],
            Mode.Alone => [Listed(side, lot, _ => ""), "COMPARE_CASES"],
            _ => lot.SelectMany(one => new[] { "COMPARE_KEEP", $"(command \"_.OPEN\" \"{Writable(side, one.Drawing)}\")", Listed(side, [one], _ => ""), "COMPARE_CASES" }).ToArray()
        };
        var name = $"{Path.GetFileName(side.Folder)} {lot[0].Id}{(lot.Length > 1 ? $" and {lot.Length - 1} more" : "")}";
        var drawing = mode == Mode.Alone ? lot[0].Drawing : Case.Fixture(Root, "blank");
        return Play(side, name, drawing, Loading(side, lines), TimeSpan.FromSeconds(150 + 2 * lot.Length));
    }

    async Task InWindows(Side side, Case[] cases)
    {
        await screen.WaitAsync();
        try
        {
            for (var (rest, barren) = (cases, 0); rest.Length > 0 && barren < 3;)
            {
                await using var window = await AcadWindow.Open(side.Autocad, Work, $"{side.Folder}/support", Case.Fixture(Root, "blank"), ["(setvar \"FILEDIA\" 0)", "(setvar \"REPORTERROR\" 0)", .. Loaded(side)]);
                var answered = 0;
                while (answered < rest.Length && await Answers(window, side, rest[answered])) answered++;
                barren = answered == 0 ? barren + 1 : 0;
                rest = [.. rest.Skip(answered + 1)];
            }
        }
        finally { screen.Release(); }
    }

    async Task<bool> Answers(AcadWindow window, Side side, Case one)
    {
        var failure = await window.Run(one.Drawing, [Listed(side, [one], _ => ""), "COMPARE_CASES", .. one.Answers], CaseInWindow);
        if (window.ClosedDialogs.Count > 0) File.WriteAllText(Diff.Dialogs(side, one), JsonSerializer.Serialize(window.ClosedDialogs));
        if (failure is null && File.Exists($"{side.Of(one)}/state.json")) return true;
        Deaths.Enqueue($"{Path.GetFileName(side.Folder)} {one.Id}: {failure ?? "no answer"}");
        return false;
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
