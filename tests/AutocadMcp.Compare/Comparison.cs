using System.Diagnostics;
using System.Text.RegularExpressions;

namespace AutocadMcp.Compare;

static class Comparison
{
    public static async Task<int> Run(Runner runner, string oldEngine, string newEngine, IReadOnlyCollection<string> families, IReadOnlyCollection<Regex> operations, bool document, int? mix, int show)
    {
        var clock = Stopwatch.StartNew();
        var (cases, skipped) = Case.Load(runner.Root, families, operations);
        var (old, now) = (runner.Side("old", oldEngine), runner.Side("new", newEngine));
        var mixed = cases.ToArray();
        if (mix is { } seed) new Random(seed).Shuffle(mixed);

        var usual = document ? Mode.Alone : Mode.Beside;
        await Task.WhenAll(runner.Run(old, cases, usual), runner.Run(now, mixed, usual));
        var opened = document ? [] : cases.Where(c => NeedsDocument(old, c) && NeedsDocument(now, c)).ToHashSet();
        await Task.WhenAll(runner.Run(old, [.. opened], Mode.Opened), runner.Run(now, [.. mixed.Where(opened.Contains)], Mode.Opened));

        var changes = cases.ToDictionary(c => c, c => Diff.Between(Diff.Read(old, c), Diff.Read(now, c)));
        var again = runner.Side("again", old.Engine);
        var (varying, varied, runs) = (0, new HashSet<Case>(), 1);
        foreach (var more in new[] { 1, 6 })
        {
            var repeats = cases.Where(c => changes[c].Count > 0).SelectMany(c => Enumerable.Range(runs, more).Select(n => (Case: c, Copy: c with { Id = $"{c.Id}~{n}" }))).ToArray();
            await Task.WhenAll(
                runner.Run(again, [.. repeats.Where(r => !opened.Contains(r.Case)).Select(r => r.Copy)], usual),
                runner.Run(again, [.. repeats.Where(r => opened.Contains(r.Case)).Select(r => r.Copy)], Mode.Opened));
            foreach (var (one, copy) in repeats)
            {
                var noise = Diff.Between(Diff.Read(old, one), Diff.Read(again, copy)).Select(c => c.At).ToHashSet();
                var gone = changes[one].RemoveAll(c => noise.Contains(c.At) && c.Old?.ValueKind == c.New?.ValueKind);
                varying += gone;
                if (gone > 0) varied.Add(one);
            }
            runs += more;
        }

        var different = cases.Where(c => changes[c].Count > 0).ToArray();
        foreach (var one in different) Diff.Print(one.Id, changes[one], show);
        foreach (var death in runner.Deaths) Console.WriteLine($"DIED {death}");
        if (opened.Count > 0) Console.WriteLine($"{opened.Count} cases ran again with the drawing open as a document");
        if (varying > 0) Console.WriteLine($"{varying} places in {varied.Count} cases change from run to run of the old engine and were left out");
        Console.WriteLine($"same {cases.Count - different.Length}  different {different.Length}  skipped {skipped}  of {cases.Count + skipped}  {clock.Elapsed.TotalSeconds:0} s");
        return different.Length > 0 || !runner.Deaths.IsEmpty ? 1 : 0;
    }

    static bool NeedsDocument(Side side, Case one) =>
        File.Exists($"{side.Of(one)}/answer.json") && File.ReadAllText($"{side.Of(one)}/answer.json").Contains("\"DOCUMENT_REQUIRED\"");
}
