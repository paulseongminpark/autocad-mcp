using System.Numerics;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace AutocadMcp.Engine;

readonly record struct Bearer(ObjectId Source, Point3d? Place);

static class IdleSources
{
    const int Doubted = 4;

    public static IEnumerable<ObjectId[]> Choices(ObjectId[] sources, Bearer[][] parts, Func<ObjectId, Point3d, bool> bears, Func<ObjectId, bool> isGone)
    {
        var borne = parts.SelectMany(part => part.Select(bearer => (bearer.Source, bearer.Place, Part: part))).ToLookup(b => b.Source);
        var idle = sources.Where(isGone).ToHashSet();
        foreach (var id in sources.Where(id => !idle.Contains(id)).OrderBy(id => borne[id].Count()))
            if (borne[id].All(b => b.Place is { } place && Others(sources, id).Any(other => bears(other, place)))) idle.Add(id);
        var doubtful = sources.Where(id => !idle.Contains(id) && borne[id].All(b => Others(b.Part.Select(bearer => bearer.Source), id).Any())).Take(Doubted).ToArray();
        return from choice in Enumerable.Range(0, 1 << doubtful.Length).OrderBy(choice => BitOperations.PopCount((uint)choice))
               let left = idle.Concat(doubtful.Where((_, i) => (choice >> i & 1) == 1)).ToHashSet()
               where left.Count > 0 && left.Count < sources.Length && parts.All(part => part.Any(bearer => !left.Contains(bearer.Source)) || part.All(bearer => idle.Contains(bearer.Source)))
               select left.ToArray();

        IEnumerable<ObjectId> Others(IEnumerable<ObjectId> ids, ObjectId id) => ids.Where(other => other != id && !idle.Contains(other));
    }
}
