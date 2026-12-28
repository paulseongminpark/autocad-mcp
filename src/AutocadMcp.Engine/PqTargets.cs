using Autodesk.AutoCAD.DatabaseServices;

namespace AutocadMcp.Engine;

sealed class PqTargets(Job job)
{
    readonly HashSet<ObjectId> definitions = [];

    public int Definitions => definitions.Count;
    public int Xrefs { get; private set; }

    public static Entity[] Of(Job job, string[] handles)
    {
        if (handles.Length == 0) throw new OpError("MISSING_ARG", "handles is empty; cad.query_entities finds them");
        return [.. handles.Select(h => job.Id(h)).Distinct().Select(id => job.Open<Entity>(id)).Select(e =>
            Owner(job, e) is { IsFromExternalReference: false, IsDependent: false } ? e : throw new OpError("XREF_READ_ONLY", $"{e.Handle} belongs to an external reference; label it in that drawing"))];
    }

    public static bool IsShared(Job job, Entity entity) => entity is BlockReference || !Owner(job, entity).IsLayout;

    static BlockTableRecord Owner(Job job, Entity entity) => job.Open<BlockTableRecord>(entity.OwnerId);

    public IEnumerable<Entity> Within(IEnumerable<Entity> entities)
    {
        foreach (var entity in entities)
        {
            yield return entity;
            if (entity is not BlockReference placed || PqClasses.Definition(job, placed) is var definition && !definitions.Add(definition.ObjectId)) continue;
            if (definition.IsFromExternalReference || definition.IsDependent) Xrefs++;
            else foreach (var inner in Within(PqClasses.In(job, definition))) yield return inner;
        }
    }
}
