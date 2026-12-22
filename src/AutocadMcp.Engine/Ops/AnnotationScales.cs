using Autodesk.AutoCAD.DatabaseServices;

namespace AutocadMcp.Engine.Ops;

static class AnnotationScales
{
    const string Collection = "ACDB_ANNOTATIONSCALES";

    [Op("inspect.annoscale.list", "List the annotation scales of the drawing")]
    static object List(Job job)
    {
        var scales = Scales(job);
        var current = scales.CurrentContext?.UniqueIdentifier;
        var found = scales.Cast<ObjectContext>().Select(c =>
        {
            var report = new Dictionary<string, object?> { ["name"] = c.Name, ["unique_identifier"] = (long)c.UniqueIdentifier, ["is_current"] = c.UniqueIdentifier == current };
            return c is AnnotationScale s ? report.With(new { paper_units = s.PaperUnits, drawing_units = s.DrawingUnits, scale = s.Scale }) : report;
        }).ToArray();
        return new { collection = Collection, count = found.Length, annotation_scale_contexts = found, mode = "kForRead" };
    }

    [Op("inspect.entity.annoscale.contexts", "Which annotation scales one object takes part in")]
    static object Contexts(Job job, string handle = "")
    {
        if (handle.Length == 0) throw new OpError("MISSING_ARG", "handle is required");
        var found = job.Tr.GetObject(job.Id(handle, "HANDLE_NOT_FOUND"), OpenMode.ForRead);
        var supports = found.SupportsCollection(Collection);
        var names = supports ? Scales(job).Cast<ObjectContext>().Where(found.HasContext).Select(c => c.Name).ToArray() : [];
        return new { handle, class_name = found.GetRXClass().Name, supports_annotation_scales = supports, annotation_scale_contexts = names, count = names.Length, mode = "kForRead" };
    }

    static ObjectContextCollection Scales(Job job)
    {
        var manager = job.Db.ObjectContextManager ?? throw new OpError("CONTEXT_MANAGER_UNAVAILABLE", "database has no object context manager");
        return manager.GetContextCollection(Collection) ?? throw new OpError("ANNOSCALE_COLLECTION_MISSING", $"{Collection} is not present");
    }
}
