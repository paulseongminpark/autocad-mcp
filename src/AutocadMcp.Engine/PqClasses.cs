using Autodesk.AutoCAD.DatabaseServices;

namespace AutocadMcp.Engine;

enum PqState { Unlabeled, Uniform, Mixed }

readonly record struct PqClass(PqState State, string? Id = null, string? Kind = null);

readonly record struct PqPlace(Entity Entity, PqClass Class, string Scope, string Path);

sealed class PqClasses(Job job)
{
    readonly Dictionary<ObjectId, PqClass> known = [];
    readonly HashSet<ObjectId> open = [];

    public int MixedBlocks { get; private set; }
    public int Unresolved { get; private set; }

    public static IEnumerable<BlockTableRecord> Blocks(Job job) => job.Open<BlockTable>(job.Db.BlockTableId).Cast<ObjectId>().Select(id => job.Open<BlockTableRecord>(id)).Where(b => !b.IsFromExternalReference && !b.IsDependent);

    public static IEnumerable<Entity> In(Job job, BlockTableRecord block) => block.Cast<ObjectId>().Select(id => job.Open<DBObject>(id)).OfType<Entity>();

    public static BlockTableRecord Definition(Job job, BlockReference placed) => job.Open<BlockTableRecord>(placed.IsDynamicBlock && !placed.DynamicBlockTableRecord.IsNull ? placed.DynamicBlockTableRecord : placed.BlockTableRecord);

    public PqClass Of(Entity entity) => new PqFields(entity) is { ClassId: { } id } fields && !(entity is BlockReference && fields.IsDerived) ? new(PqState.Uniform, id, fields.ClassKind)
        : entity is BlockReference placed ? Of(Definition(job, placed)) : default;

    PqClass Of(BlockTableRecord definition)
    {
        if (known.TryGetValue(definition.ObjectId, out var found)) return found;
        if (!open.Add(definition.ObjectId)) return new(PqState.Mixed);
        var parts = In(job, definition).Select(Of).ToArray();
        open.Remove(definition.ObjectId);
        return known[definition.ObjectId] = Together(parts);
    }

    static PqClass Together(PqClass[] parts)
    {
        if (parts.All(p => p.State == PqState.Unlabeled)) return default;
        if (parts.Any(p => p.State != PqState.Uniform || !p.Id!.Equals(parts[0].Id, StringComparison.OrdinalIgnoreCase))) return new(PqState.Mixed);
        return parts[0] with { Kind = parts.All(p => p.Kind == parts[0].Kind) ? parts[0].Kind : null };
    }

    public List<PqPlace> Places()
    {
        var space = job.Open<BlockTableRecord>(job.Db.CurrentSpaceId);
        var found = new List<PqPlace>();
        Walk(space, $"SPACE:{space.Handle}", found);
        return found;
    }

    void Walk(BlockTableRecord block, string scope, List<PqPlace> found)
    {
        foreach (var entity in In(job, block))
        {
            var (label, path) = (Of(entity), $"{scope}/{entity.Handle}");
            if (label.State == PqState.Uniform) found.Add(new(entity, label, scope, path));
            if (label.State != PqState.Mixed) continue;
            MixedBlocks++;
            var definition = Definition(job, (BlockReference)entity);
            if (open.Add(definition.ObjectId))
            {
                Walk(definition, path, found);
                open.Remove(definition.ObjectId);
            }
            else Unresolved++;
        }
    }
}
