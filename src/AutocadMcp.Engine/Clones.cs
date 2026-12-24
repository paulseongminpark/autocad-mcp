using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;

namespace AutocadMcp.Engine;

static class Clones
{
    static readonly RXClass[] Tying = [RXObject.GetClass(typeof(Hatch)), RXObject.GetClass(typeof(Group)), DimensionTies.Link];

    public static ObjectId[] Make(Job job, ObjectId[] sources, ObjectId space)
    {
        using var ids = new ObjectIdCollection(sources);
        using var map = new IdMapping();
        job.Db.DeepCloneObjects(ids, space, map, false);
        var made = map.Cast<IdPair>().Where(pair => pair.IsCloned).Select(pair => pair.Value).ToHashSet();
        foreach (var id in made.Where(id => !id.IsErased)) TieOnlyTo(made, job.Open<DBObject>(id, true));
        return [.. sources.Select(id => map[id].Value)];
    }

    static void TieOnlyTo(HashSet<ObjectId> made, DBObject clone)
    {
        foreach (var other in Listeners.Of(clone).Where(other => Tying.Contains(other.ObjectClass) && !made.Contains(other))) Interop.Check((int)Listeners.Remove(clone, other));
        if (clone is Leader { Annotation.IsNull: false } leader && !made.Contains(leader.Annotation)) leader.Annotation = ObjectId.Null;
        else if (clone is Hatch hatch && HatchTies.Sources(hatch)?.SelectMany(ids => ids).All(made.Contains) == false) hatch.Associative = false;
        else if (clone.ObjectId.ObjectClass == DimensionTies.Link) DimensionTies.KeepOnly(clone, made.Contains);
    }
}
