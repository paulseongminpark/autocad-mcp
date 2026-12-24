using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AutocadMcp.Compare;

static class Comparison
{
    public static async Task<int> Run(Runner runner, string oldEngine, string newEngine, IReadOnlyCollection<string> families, IReadOnlyCollection<Regex> operations, Mode usual, int? mix, int show)
    {
        var clock = Stopwatch.StartNew();
        var (cases, skipped) = Case.Load(runner.Root, families, operations, usual == Mode.Window);
        var (old, now) = (runner.Side("old", oldEngine), runner.Side("new", newEngine));
        var mixed = cases.ToArray();
        if (mix is { } seed) new Random(seed).Shuffle(mixed);

        await Task.WhenAll(runner.Run(old, cases, usual), runner.Run(now, mixed, usual));
        var opened = usual != Mode.Beside ? [] : cases.Where(c => NeedsDocument(old, c) || NeedsDocument(now, c)).ToHashSet();
        await Task.WhenAll(runner.Run(old, [.. opened], Mode.Opened), runner.Run(now, [.. mixed.Where(opened.Contains)], Mode.Opened));

        var changes = cases.ToDictionary(c => c, c => Diff.Between(Diff.Read(old, c), Diff.Read(now, c)));
        var (again, anew) = (runner.Side("again", old.Engine), runner.Side("anew", now.Engine));
        var (varying, varied, either, runs) = (0, new HashSet<Case>(), new SortedSet<string>(), 1);
        foreach (var (more, newToo) in new[] { (1, false), (6, true) })
        {
            var repeats = cases.Where(c => changes[c].Count > 0 && Diff.Read(old, c) is not null && Diff.Read(now, c) is not null).SelectMany(c => Enumerable.Range(runs, more).Select(n => (Case: c, Copy: c with { Id = $"{c.Id}~{n}" }))).ToArray();
            Task Repeat(Side side) => Task.WhenAll(
                runner.Run(side, [.. repeats.Where(r => !opened.Contains(r.Case)).Select(r => r.Copy)], usual),
                runner.Run(side, [.. repeats.Where(r => opened.Contains(r.Case)).Select(r => r.Copy)], Mode.Opened));
            await Task.WhenAll(Repeat(again), newToo ? Repeat(anew) : Task.CompletedTask);
            foreach (var (one, copy) in repeats)
            {
                var (before, after, rerun) = (Diff.Read(old, one), Diff.Read(now, one), Diff.Read(again, copy));
                var (moves, unlike) = (Places(before, rerun), Places(rerun, after));
                var gone = changes[one].RemoveAll(c => moves.Contains(c.At) && (c.Old?.ValueKind == c.New?.ValueKind || !unlike.Contains(c.At)));
                varying += gone;
                if (gone > 0) varied.Add(one);
                if (!newToo || Diff.Read(anew, copy) is not { } renewed) continue;
                var (itself, away) = (Places(after, renewed), Places(before, renewed));
                if (changes[one].RemoveAll(c => itself.Contains(c.At) && !away.Contains(c.At)) > 0) either.Add(one.Id);
            }
            runs += more;
        }

        var different = cases.Where(c => changes[c].Count > 0).ToArray();
        foreach (var one in different) Diff.Print(one.Id, changes[one], show);
        foreach (var death in runner.Deaths) Console.WriteLine($"DIED {death}");
        var early = Runner.ClosedTooEarly(now, cases.Select(now.Of));
        if (opened.Count > 0) Console.WriteLine($"{opened.Count} cases ran again with the drawing open as a document");
        if (cases.Count(c => File.Exists(Diff.Dialogs(old, c)) || File.Exists(Diff.Dialogs(now, c))) is > 0 and var dialogs) Console.WriteLine($"{dialogs} cases opened a dialog, which was closed");
        if (varying > 0) Console.WriteLine($"{varying} places in {varied.Count} cases change from run to run of the old engine and were left out");
        if (either.Count > 0) Console.WriteLine($"the new engine answers both as before and otherwise, left out: {string.Join(", ", either)}");
        Console.WriteLine($"same {cases.Count - different.Length}  different {different.Length}  skipped {skipped}  of {cases.Count + skipped}  {clock.Elapsed.TotalSeconds:0} s");
        return different.Length + early > 0 || !runner.Deaths.IsEmpty ? 1 : 0;
    }

    static HashSet<string> Places(JsonElement? one, JsonElement? other) => [.. Diff.Between(one, other).Select(c => c.At)];

    static bool NeedsDocument(Side side, Case one) =>
        File.Exists($"{side.Of(one)}/answer.json") && File.ReadAllText($"{side.Of(one)}/answer.json").Contains("\"DOCUMENT_REQUIRED\"");
}
