using System.ComponentModel;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;

namespace AutocadMcp.Engine.Ops;

static class Overrules
{
    const string TargetHelp = "Class the overrule is hung on, such as AcDbLine; its derived classes are covered too";
    const string KindHelp = "object, drawable, geometry, transform, osnap, subentity, properties, highlight, highlightstate, visibility, grip, queryx or dimstyle";

    static readonly Dictionary<string, (string Class, Func<IRule> Make)> Kinds = new()
    {
        ["object"] = ("AcDbObjectOverrule", () => new ManagedRule(new CountedObject())),
        ["drawable"] = ("AcGiDrawableOverrule", () => new ManagedRule(new CountedDrawable())),
        ["geometry"] = ("AcDbGeometryOverrule", () => new ManagedRule(new CountedGeometry())),
        ["transform"] = ("AcDbTransformOverrule", () => new ManagedRule(new CountedTransform())),
        ["osnap"] = ("AcDbOsnapOverrule", () => new ManagedRule(new CountedOsnap())),
        ["subentity"] = ("AcDbSubentityOverrule", () => new ManagedRule(new CountedSubentity())),
        ["properties"] = ("AcDbPropertiesOverrule", () => new ManagedRule(new CountedProperties())),
        ["highlight"] = ("AcDbHighlightOverrule", () => new ManagedRule(new CountedHighlight())),
        ["highlightstate"] = ("AcDbHighlightStateOverrule", () => new ManagedRule(new CountedHighlightState())),
        ["visibility"] = ("AcDbVisibilityOverrule", () => new ManagedRule(new CountedVisibility())),
        ["grip"] = ("AcDbGripOverrule", () => new ManagedRule(new CountedGrip())),
        ["queryx"] = ("AcRxQueryXOverrule", () => new QueryXRule()),
        ["dimstyle"] = ("AcDbDimensionStyleOverrule", () => new ManagedRule(new CountedDimensionStyle()))
    };

    static RXClass Class(string name) => SystemObjects.ClassDictionary.Contains(name) ? (RXClass)SystemObjects.ClassDictionary[name]
        : throw new OpError("INVALID_ARGUMENT", $"no class {name} is registered in AutoCAD");

    static T While<T>(string kind, RXClass target, Func<RXClass, T> look)
    {
        if (!Kinds.TryGetValue(kind, out var known)) throw new OpError("INVALID_ARGUMENT", $"overrule_kind {kind} is not one of {string.Join(", ", Kinds.Keys)}");
        var before = Overrule.Overruling;
        var rule = known.Make();
        rule.Add(target);
        Overrule.Overruling = true;
        try { return look(Class(known.Class)); }
        finally
        {
            rule.Remove(target);
            Overrule.Overruling = before;
        }
    }

    static object Install(Job job, string kind, string target)
    {
        var on = Class(target);
        using var subject = Subject(on);
        using var stage = new OverruleStage(job);
        return While(kind, on, overrule =>
        {
            Fired.Calls.Clear();
            stage.Play();
            var fired = Fired.Calls.OrderBy(c => c.Key).ToDictionary(c => c.Key, c => c.Value);
            return new
            {
                overrule_class = overrule.Name,
                target_class = on.Name,
                registered = true,
                add_status = 0,
                has_overrule_after_add = Overrule.HasOverrule(subject, overrule),
                is_applicable = subject.GetRXClass().IsDerivedFrom(on),
                removed = true,
                effect_fires = fired.Count > 0 ? "observed" : "not_observed",
                fired = fired.Values.Sum(),
                fired_methods = fired
            };
        });
    }

    static RXObject Subject(RXClass on) => new[] { "AcDbPoint", "AcDbLine", "AcDbAlignedDimension", on.Name }.Select(Class).Where(c => c.IsDerivedFrom(on)).Select(c => c.Create()).FirstOrDefault(o => o is not null)
        ?? throw new OpError("INVALID_ARGUMENT", $"{on.Name} has no object to test an overrule on");

    [Op("overrule.install", "Hang an object overrule on a class, use objects of that class, count what the overrule caught, and take it off")]
    static object Any(Job job, [Description(TargetHelp)] string targetClass = "AcDbEntity") => Install(job, "object", targetClass);

    [Op("overrule.object.install", "Test an overrule of opening, closing, erasing and cloning")]
    static object Object(Job job, [Description(TargetHelp)] string targetClass = "AcDbEntity") => Install(job, "object", targetClass);

    [Op("overrule.drawable.install", "Test an overrule of drawing")]
    static object Drawable(Job job, [Description(TargetHelp)] string targetClass = "AcDbEntity") => Install(job, "drawable", targetClass);

    [Op("overrule.geometry.install", "Test an overrule of extents and intersections")]
    static object Geometry(Job job, [Description(TargetHelp)] string targetClass = "AcDbEntity") => Install(job, "geometry", targetClass);

    [Op("overrule.transform.install", "Test an overrule of moving and exploding")]
    static object Transform(Job job, [Description(TargetHelp)] string targetClass = "AcDbEntity") => Install(job, "transform", targetClass);

    [Op("overrule.osnap.install", "Test an overrule of object snaps")]
    static object Osnap(Job job, [Description(TargetHelp)] string targetClass = "AcDbEntity") => Install(job, "osnap", targetClass);

    [Op("overrule.subentity.install", "Test an overrule of faces, edges and vertices")]
    static object Subentity(Job job, [Description(TargetHelp)] string targetClass = "AcDbEntity") => Install(job, "subentity", targetClass);

    [Op("overrule.properties.install", "Test an overrule of the LIST text and the COM class id")]
    static object Properties(Job job, [Description(TargetHelp)] string targetClass = "AcDbEntity") => Install(job, "properties", targetClass);

    [Op("overrule.highlight.install", "Test an overrule of highlighting")]
    static object Highlight(Job job, [Description(TargetHelp)] string targetClass = "AcDbEntity") => Install(job, "highlight", targetClass);

    [Op("overrule.highlightstate.install", "Test an overrule of the highlight state")]
    static object HighlightState(Job job, [Description(TargetHelp)] string targetClass = "AcDbEntity") => Install(job, "highlightstate", targetClass);

    [Op("overrule.visibility.install", "Test an overrule of visibility")]
    static object Visibility(Job job, [Description(TargetHelp)] string targetClass = "AcDbEntity") => Install(job, "visibility", targetClass);

    [Op("overrule.grip.install", "Test an overrule of grips and stretch points")]
    static object Grip(Job job, [Description(TargetHelp)] string targetClass = "AcDbEntity") => Install(job, "grip", targetClass);

    [Op("overrule.queryx.install", "Test an overrule of protocol extension lookups")]
    static object QueryX(Job job, [Description(TargetHelp)] string targetClass = "AcRxObject") => Install(job, "queryx", targetClass);

    [Op("overrule.dimstyle.install", "Test an overrule of dimension styles")]
    static object DimensionStyle(Job job, [Description(TargetHelp)] string targetClass = "AcDbDimension") => Install(job, "dimstyle", targetClass);

    static object Query(Job job, string kind, string? handle)
    {
        var entity = handle is null ? null : job.Open<Entity>(handle);
        using var point = entity is null ? new DBPoint() : null;
        var subject = entity ?? point!;
        var on = Class("AcDbEntity");
        return While(kind, on, overrule => new
        {
            overrule_class = overrule.Name,
            subject_class = subject.GetRXClass().Name,
            used_handle = entity is not null,
            registered = true,
            is_applicable = subject.GetRXClass().IsDerivedFrom(on),
            has_overrule = Overrule.HasOverrule(subject, overrule),
            removed = true
        });
    }

    [Op("overrule.applicable", "Whether an overrule hung on every entity covers an object")]
    static object Applicable(Job job, [Description(KindHelp)] string overruleKind = "object", string? handle = null) => Query(job, overruleKind, handle);

    [Op("overrule.query.has", "Whether AutoCAD reports an overrule hung on every entity for an object")]
    static object Has(Job job, [Description(KindHelp)] string overruleKind = "object", string? handle = null) => Query(job, overruleKind, handle);

    [Op("overrule.remove", "Hang an overrule on every entity, take it off, and check that it is gone")]
    static object Remove(Job job, [Description(KindHelp)] string overruleKind = "object")
    {
        using var point = new DBPoint();
        var (overrule, had) = While(overruleKind, Class("AcDbEntity"), o => (o, Overrule.HasOverrule(point, o)));
        var before = Overrule.Overruling;
        Overrule.Overruling = true;
        var left = Overrule.HasOverrule(point, overrule);
        Overrule.Overruling = before;
        return new { overrule_class = overrule.Name, added = true, had_overrule_before_remove = had, remove_status = 0, has_overrule_after_remove = left, removed = !left };
    }

    [Op("overrule.global.enable", "Read the switch that turns every overrule on or off; with enable, try the new value and put the old one back")]
    static object Global(Job job, bool? enable = null)
    {
        var before = Overrule.Overruling;
        if (enable is { } wanted) Overrule.Overruling = wanted;
        var observed = Overrule.Overruling;
        Overrule.Overruling = before;
        return new { is_overruling = before, toggle_requested = enable is not null, observed_after_set = observed, restored = Overrule.Overruling == before };
    }
}
