using Autodesk.AutoCAD.DatabaseServices;

namespace AutocadMcp.Engine.Ops;

static class PqEditing
{
    const int Longest = 255;

    [Op("pq_label.class.set", "Label objects with a class; a block is labelled through what is in it", Writes = true)]
    static object SetClass(Job job, string[] handles, string classId, string classKind, bool overwrite = false, bool allowSharedDefinitions = false)
    {
        var (id, kind) = (Plain(classId), Kind(classKind));
        var targets = Allowed(job, handles, allowSharedDefinitions);
        var there = new PqTargets(job).Within(targets).Select(e => (Entity: e, Fields: new PqFields(e))).ToArray();
        if (kind == PqFields.Stuff && there.Any(t => t.Fields.InstanceId is not null)) throw WithInstance();
        if (!overwrite && there.Count(t => t.Fields.ClassId is not null && !(t.Entity is BlockReference && t.Fields.IsDerived)) is > 0 and var labelled)
            throw new OpError("LABEL_EXISTS", $"{labelled} objects have a class already; overwrite=true replaces it");
        return Label(job, targets, (entity, fields) => entity is BlockReference ? fields.ClearClass(job) : fields.SetClass(job, id, kind));
    }

    [Op("pq_label.class.clear", "Take the class off objects, and off what is in a block", Writes = true)]
    static object ClearClass(Job job, string[] handles, bool allowSharedDefinitions = false) =>
        Label(job, Allowed(job, handles, allowSharedDefinitions), (_, fields) => fields.ClearClass(job));

    [Op("pq_label.class.set_kind", "Make every object of a class THING or STUFF, in all blocks and layouts", Writes = true)]
    static object SetKind(Job job, string classId, string classKind)
    {
        var (id, kind) = (Plain(classId), Kind(classKind));
        var classes = new PqClasses(job);
        if (kind == PqFields.Stuff && Everything(job).Any(e => new PqFields(e).InstanceId is not null && Is(classes.Of(e).Id, id))) throw WithInstance();
        return Everywhere(job, fields => Is(fields.ClassId, id) && !fields.IsDerived && fields.SetClass(job, fields.ClassId!, kind));
    }

    [Op("pq_label.instance.set", "Give objects one instance id", Writes = true)]
    static object SetInstance(Job job, string[] handles, string instanceId) => Instance(job, handles, Plain(instanceId));

    [Op("pq_label.instance.new", "Give objects one new instance id", Writes = true)]
    static object NewInstance(Job job, string[] handles) => Instance(job, handles, Guid.NewGuid().ToString());

    [Op("pq_label.instance.clear", "Take the instance id off objects", Writes = true)]
    static object ClearInstance(Job job, string[] handles) => Instance(job, handles, null);

    [Op("pq_label.sync", "Write on every block reference the class it takes from what is in it", Writes = true)]
    static object Sync(Job job) => Synchronize(job);

    [Op("pq_label.migrate", "Move labels kept under COMPANY_PQ to the user text that Rhino reads", Writes = true)]
    static object Migrate(Job job) => Everywhere(job, fields => fields.Modernize(job));

    static Entity[] Allowed(Job job, string[] handles, bool shared)
    {
        var targets = PqTargets.Of(job, handles);
        return shared || targets.FirstOrDefault(t => PqTargets.IsShared(job, t)) is not { } one ? targets
            : throw new OpError("SHARED_DEFINITION", $"{one.Handle} is a block or in one, so its other placements change too; allow_shared_definitions=true accepts that");
    }

    static object Label(Job job, Entity[] targets, Func<Entity, PqFields, bool> edit)
    {
        var reached = new PqTargets(job);
        var changed = reached.Within(targets).Count(e => edit(e, new(e)));
        return new { changed, skipped_xrefs = reached.Xrefs, shared_definitions = reached.Definitions, sync = Synchronize(job) };
    }

    static object Everywhere(Job job, Func<PqFields, bool> edit)
    {
        var changed = Everything(job).Count(e => edit(new(e)));
        return new { changed, sync = Synchronize(job), scope = "all_host_block_records" };
    }

    static object Instance(Job job, string[] handles, string? id)
    {
        var targets = PqTargets.Of(job, handles);
        var classes = new PqClasses(job);
        if (id is not null && targets.FirstOrDefault(t => classes.Of(t).Kind == PqFields.Stuff) is { } stuff) throw new OpError("STUFF_HAS_NO_INSTANCE", $"{stuff.Handle} is {PqFields.Stuff}, which carries no {PqFields.Instance}");
        var changed = targets.Count(t => new PqFields(t).SetInstance(job, id));
        return new { changed, unchanged = targets.Length - changed, instance_id = id };
    }

    static object Synchronize(Job job)
    {
        var classes = new PqClasses(job);
        var (updated, cleared) = (0, 0);
        foreach (var placed in Everything(job).OfType<BlockReference>())
        {
            var fields = new PqFields(placed);
            if (fields.ClassId is not null && !fields.IsDerived) continue;
            var whole = classes.Of(placed);
            if (whole.State == PqState.Uniform) updated += fields.SetClass(job, whole.Id!, whole.Kind, derived: true) ? 1 : 0;
            else if (fields.IsDerived) cleared += fields.ClearClass(job) ? 1 : 0;
        }
        return new { updated, cleared };
    }

    static IEnumerable<Entity> Everything(Job job) => PqClasses.Blocks(job).SelectMany(b => PqClasses.In(job, b));

    static OpError WithInstance() => new("STUFF_HAS_NO_INSTANCE", $"objects of this class carry {PqFields.Instance}, which {PqFields.Stuff} does not; pq_label.instance.clear takes it off");

    static string Plain(string id, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(id))] string name = "") =>
        id.Length <= Longest && PqFields.IsPlain(id) ? id : throw new OpError("INVALID_ARGUMENT", $"{System.Text.Json.JsonNamingPolicy.SnakeCaseLower.ConvertName(name)} is 1 to {Longest} characters without spaces, quotes and semicolons");

    static string Kind(string kind) => kind is PqFields.Thing or PqFields.Stuff ? kind : throw new OpError("INVALID_ARGUMENT", $"class_kind is {PqFields.Thing} or {PqFields.Stuff}");

    static bool Is(string? one, string two) => two.Equals(one, StringComparison.OrdinalIgnoreCase);
}
