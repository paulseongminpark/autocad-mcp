using Autodesk.AutoCAD.DatabaseServices;

namespace AutocadMcp.Engine.Ops;

static class PqReading
{
    [Op("pq_label.inspect", "Class, kind and instance stored on objects, and the class a block takes from what is in it")]
    static object Inspect(Job job, string[] handles)
    {
        var classes = new PqClasses(job);
        return new
        {
            objects = PqTargets.Of(job, handles).Select(entity =>
            {
                var (fields, whole) = (new PqFields(entity), classes.Of(entity));
                return new { handle = entity.Handle, class_id = fields.ClassId, class_kind = fields.ClassKind, instance_id = fields.InstanceId, derived = fields.IsDerived, effective_class = whole.Id, effective_kind = whole.Kind, state = whole.State.ToString() };
            }).ToArray()
        };
    }

    [Op("pq_label.inventory", "Objects and instances of every class in the current space, through nested blocks")]
    static object Inventory(Job job)
    {
        var classes = new PqClasses(job);
        var places = classes.Places();
        return new
        {
            rows = places.GroupBy(p => p.Class.Id!, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase).Select(g => new
            {
                class_id = g.Key,
                class_kind = g.Select(p => p.Class.Kind).Distinct().ToArray() is [{ } kind] ? kind : "UNKNOWN",
                objects = g.Count(),
                instances = g.Select(InstanceKey).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                block_instances = g.Count(p => p.Entity is BlockReference),
                standalone_entities = g.Count(p => p.Entity is not BlockReference)
            }).ToArray(),
            mixed_or_incomplete_blocks = classes.MixedBlocks,
            unresolved_paths = classes.Unresolved
        };
    }

    [Op("pq_label.validate", "Faults in the stored labels of every block, and in the classes and instances of the current space")]
    static object Validate(Job job)
    {
        var classes = new PqClasses(job);
        var places = classes.Places();
        var issues = PqClasses.Blocks(job).SelectMany(block => PqClasses.In(job, block).SelectMany(entity => Stored(block, entity))).Concat(places.SelectMany(Meant)).Concat(Shared(places)).ToArray();
        return new
        {
            scope = "physical_all_host_records_and_current_space_occurrences",
            errors = issues.Count(i => !i.Problem.Warning),
            warnings = issues.Count(i => i.Problem.Warning),
            semantic_objects = places.Count,
            unresolved_paths = classes.Unresolved,
            issues = issues.Select(i => new { code = i.Problem.Code, path = i.Path, class_id = i.Class, message = i.Problem.Message, severity = i.Problem.Warning ? "Warning" : "Error" }).ToArray()
        };
    }

    static IEnumerable<(PqProblem Problem, string Path, string Class)> Stored(BlockTableRecord block, Entity entity)
    {
        var fields = new PqFields(entity);
        return fields.Problems().Select(p => (p, $"BTR:{block.Name}/{entity.Handle}", fields.ClassId ?? "<none>"));
    }

    static IEnumerable<(PqProblem Problem, string Path, string Class)> Meant(PqPlace place)
    {
        if (place.Class.Kind is null) yield return (new("UNKNOWN_CLASS_KIND", $"{PqFields.Kind} is missing, or differs inside the block; whether an instance is needed cannot be told"), place.Path, place.Class.Id!);
        if (place is { Class.Kind: PqFields.Thing, Entity: not BlockReference } && new PqFields(place.Entity).InstanceId is null)
            yield return (new("MISSING_INSTANCE", $"{PqFields.Thing} outside a block of one class has no {PqFields.Instance}"), place.Path, place.Class.Id!);
    }

    static IEnumerable<(PqProblem Problem, string Path, string Class)> Shared(List<PqPlace> places) =>
        from place in places
        let instance = new PqFields(place.Entity).InstanceId
        where instance is not null
        group (place, instance) by $"{place.Scope}\u001f{instance}".ToUpperInvariant() into same
        let classes = same.Select(s => s.place.Class.Id!).Distinct(StringComparer.OrdinalIgnoreCase).Order().ToArray()
        where classes.Length > 1
        select (new PqProblem("MULTI_CLASS_INSTANCE", $"{PqFields.Instance} '{same.First().instance}' is used by several classes in one place"), same.First().place.Path, string.Join(", ", classes));

    static string? InstanceKey(PqPlace place) => new PqFields(place.Entity).InstanceId is { } id ? $"ID:{place.Scope}:{id}" : place.Entity is BlockReference ? $"BLOCK:{place.Path}" : null;
}
