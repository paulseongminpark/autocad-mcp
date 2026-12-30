using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using AutocadMcp.Engine.Ops;

namespace AutocadMcp.Engine;

sealed record Astray(ObjectId Hatch, ObjectId Changed, Func<Hatch, bool>? IsRight = null, Sides? Sides = null);

sealed class HatchTrace : IDisposable
{
    const int Finest = -3, Coarsest = 1;

    readonly Astray astray;
    readonly ObjectId id;
    readonly ObjectId[][] sources;
    readonly Hatch before;
    readonly Point2d[] inside;
    readonly IEnumerator<(double Height, Point2d[] Inside, ObjectId[] Without)> tries;
    bool again;

    HatchTrace(Astray astray)
    {
        (this.astray, id) = (astray, astray.Hatch);
        using var hatch = id.Read<Hatch>()!;
        (sources, before, inside) = (HatchTies.Sources(hatch)!, (Hatch)hatch.Clone(), HatchTies.Inside(hatch));
        tries = Tries((int)Math.Round(Math.Log10(HatchTies.Size(hatch))), Sight.HeightSavedIn(id.Database)).GetEnumerator();
        tries.MoveNext();
    }

    public void Dispose() => before.Dispose();

    public static void Follow(IEnumerable<Astray> hatches, Action? leaveTheRest = null)
    {
        var waiting = hatches.Select(astray => new HatchTrace(astray)).ToList();
        if (waiting.Count == 0) return;
        using var sight = new Sight();
        try
        {
            foreach (var trace in waiting) HatchTies.Forget(trace.id);
            while (waiting.Count > 0)
            {
                foreach (var together in waiting.ToLookup(t => t.tries.Current.Height))
                {
                    sight.Show(together.Key);
                    leaveTheRest?.Invoke();
                    foreach (var trace in together) HatchTies.Watch(trace.id, trace.tries.Current.Without.Contains(trace.astray.Changed) ? trace.Tied.First(ids => ids.Length > 0)[0] : trace.astray.Changed);
                    Commands.EndOne();
                    foreach (var trace in together) HatchTies.Forget(trace.id);
                }
                foreach (var trace in waiting.Where(t => t.Done()).ToArray())
                {
                    trace.Dispose();
                    waiting.Remove(trace);
                }
            }
        }
        finally { foreach (var trace in waiting) trace.Dispose(); }
    }

    ObjectId[][] Tied => tries.Current.Without is { Length: > 0 } without ? [.. sources.Select(ids => ids.Except(without).ToArray())] : sources;

    IEnumerable<(double, Point2d[], ObjectId[])> Tries(int size, double saved)
    {
        if (saved <= 0) saved = Math.Pow(10, size + Coarsest);
        yield return (saved, [], []);
        if (astray is { IsRight: null, Sides: null }) yield break;
        var idle = astray.Sides?.Idle(before).ToArray() ?? [];
        foreach (var without in idle) yield return (saved, [], without);
        var insides = astray.Sides?.Insides() is { Length: > 0 } found ? found : [[]];
        for (var power = size + Finest; power <= size + Coarsest || Math.Pow(10, power) < saved; power++)
            foreach (var inside in insides)
                foreach (var without in idle.Append([])) yield return (Math.Pow(10, power), inside, without);
        yield return (saved, [], []);
    }

    bool Done()
    {
        if (IsRight())
        {
            if (tries.Current.Inside.Length > 0) HatchTies.Change(id, hatch => HatchTies.PlaceInside(hatch, inside));
            if (tries.Current.Without.Length > 0)
            {
                HatchTies.Tie(id, [.. sources.Select(ids => ids.Where(source => !source.IsErased).ToArray())], true);
                HatchTies.Forget(id);
            }
            return true;
        }
        again = true;
        if (!tries.MoveNext())
        {
            if (Strays()) HatchTies.Change(id, hatch => HatchTies.Restore(hatch, before));
            return true;
        }
        HatchTies.Change(id, hatch =>
        {
            HatchTies.Restore(hatch, before);
            if (tries.Current.Inside is { Length: > 0 } points) HatchTies.PlaceInside(hatch, points);
        });
        HatchTies.Tie(id, Tied, true);
        return false;
    }

    bool IsRight()
    {
        using var hatch = id.Read<Hatch>()!;
        return hatch.Associative && astray.IsRight?.Invoke(hatch) != false
            && (astray.Sides is not { } sides || sides.KeptBy(hatch) && sides.Stays(before, hatch) && (!again || sides.OpensNoGap(before, hatch)) && sides.AreWholeWithout(tries.Current.Without, hatch));
    }

    bool Strays()
    {
        using var hatch = id.Read<Hatch>()!;
        return hatch.Associative && astray.Sides?.Stays(before, hatch) == false;
    }
}
