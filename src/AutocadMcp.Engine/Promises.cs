using Autodesk.AutoCAD.DatabaseServices;
using AutocadMcp.Engine.Ops;

namespace AutocadMcp.Engine;

sealed class Promises
{
    readonly record struct Promise(ObjectId On, ObjectId Owner, string Property);

    readonly HashSet<Promise> made = [], unsettled = [], latest = [];

    public void Add(DBObject on, string property)
    {
        foreach (var promises in (HashSet<Promise>[])[made, unsettled, latest]) promises.Add(new(on.ObjectId, on.OwnerId, property));
    }

    public void Release(HashSet<ObjectId> stirred)
    {
        if (unsettled.Count > 0) foreach (var id in stirred) Release(id);
        stirred.Clear();
    }

    void Release(ObjectId listener)
    {
        using var link = listener.ObjectClass == DimensionTies.Link ? listener.Read<DBObject>() : null;
        var follower = link is null ? listener : DimensionTies.On(link);
        using var dimension = follower.Read<Dimension>();
        var picture = dimension?.DimBlockId ?? ObjectId.Null;
        unsettled.RemoveWhere(p => p.On == follower || !picture.IsNull && p.Owner == picture);
    }

    public void Commit(Action commit) => Hold(latest, commit);
    public void Update(Action update) => Hold(unsettled, update);
    public Action<Database> Keep() => Keep(made, " in the saved drawing");

    static void Hold(HashSet<Promise> promises, Action change)
    {
        var compare = Keep(promises, "");
        promises.Clear();
        change();
        compare(null);
    }

    static Action<Database?> Keep(IEnumerable<Promise> promises, string where)
    {
        var meant = promises.Select(p => (p.On, p.Property, Value: Text(p.On, p.Property))).ToArray();
        return saved =>
        {
            foreach (var (on, property, value) in meant)
                if (Text(saved is null ? on : saved.TryGetObjectId(on.Handle, out var kept) ? kept : default, property) is var now && now != value)
                    Warnings.Add($"{property} of {on.Handle} is {now ?? "missing"}{where}, not {value}");
        };
    }

    static string? Text(ObjectId id, string property)
    {
        using var on = id.Read<DBObject>();
        return on is null || IsGone(on.OwnerId) ? null : RxProperty.Find(on, property)?.Text(on);
    }

    static bool IsGone(ObjectId owner) => !owner.IsNull && (owner.IsErased || IsGone(OwnerOf(owner)));

    static ObjectId OwnerOf(ObjectId id)
    {
        using var on = id.Read<DBObject>();
        return on?.OwnerId ?? ObjectId.Null;
    }
}
