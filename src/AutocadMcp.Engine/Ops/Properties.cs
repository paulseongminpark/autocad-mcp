using System.ComponentModel;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;

namespace AutocadMcp.Engine.Ops;

static class Properties
{
    const string Entity = "AcDbEntity";

    [Op("inspect.property.by_name", "Find a property of a class by name and report its value type")]
    static object ByName(Job job, string @class = Entity, string property = "Layer") =>
        RxProperty.Find(RxProperty.Class(@class), property) is { } p ? new { @class, property, found = true, value_type = p.TypeName } : new { @class, property, found = false };

    [Op("inspect.property.is_readonly", "Tell whether a property can be written, on one object or on its class")]
    static object IsReadOnly(Job job, [Description("Class to look in; the class of the object when a handle is given")] string @class = "", string property = "Area", string handle = "")
    {
        var on = handle.Length > 0 ? job.Open<DBObject>(handle) : null;
        var owner = @class.Length > 0 ? RxProperty.Class(@class) : on?.GetRXClass() ?? RxProperty.Class(Entity);
        if (on is not null && !on.GetRXClass().IsDerivedFrom(owner)) throw new OpError("WRONG_OBJECT_TYPE", $"{handle} is {on.GetRXClass().Name}, not {owner.Name}");
        return (@class.Length == 0 && on is not null ? RxProperty.Find(on, property) : RxProperty.Find(owner, property)) is { } p
            ? new { @class = owner.Name, property, found = true, read_only = p.IsReadOnly(on), evaluated_on_instance = on is not null }
            : new { @class = owner.Name, property, found = false };
    }

    [Op("inspect.property.metadata", "Properties that a class itself declares, with value types and attributes")]
    static object Metadata(Job job, string @class = Entity)
    {
        var owner = RxProperty.Class(@class);
        var (properties, members) = RxProperty.Declared(owner);
        return new
        {
            @class,
            parent = owner.MyParent?.Name ?? "",
            member_count = members,
            property_count_emitted = properties.Length,
            properties = properties.Select(p => (p.Name, p.TypeName, p.Attributes)).Select(p => new { name = p.Name, value_type = p.TypeName, attribute_count = p.Attributes.Length, attributes = p.Attributes }).ToArray()
        };
    }

    [Op("inspect.entity.properties", "Every property of one object with its value, inherited ones included")]
    static object Read(Job job, string handle = "") => Walk(job, handle, false);

    [Op("extend.members.facet_provider", "Every property of one object, including those that facet providers add")]
    static object Facets(Job job, string handle = "") => Walk(job, handle, false);

    [Op("inspect.members.promoted", "Every property of one object plus the parts of its points and vectors, such as StartPoint/X")]
    static object Promoted(Job job, string handle = "") => Walk(job, handle, true);

    static object Walk(Job job, string handle, bool promoted)
    {
        var on = handle.Length > 0 ? job.Open<DBObject>(handle) : null;
        var owner = on?.GetRXClass() ?? RxProperty.Class(Entity);
        var (declared, members) = RxProperty.Declared(owner);
        RxProperty[] all = declared;
        if (on is not null)
        {
            (all, members) = RxProperty.On(on);
            members -= all.Length;
            all = [.. declared.Union(all).Union(promoted ? RxProperty.On(on, true).Properties : [])];
            members += all.Length;
        }
        string[] links = [.. all.Where(p => p.TypeName == "AcDbObjectId").Select(p => p.Name + "/")];
        return new
        {
            @class = owner.Name,
            instance = on is not null,
            member_count = members,
            property_count = all.Length,
            promoted_member_count = all.Count(p => p.Attributes.Length > 0),
            properties = all.Select(p => Describe(p, on, links.Any(p.Name.StartsWith))).ToArray()
        };
    }

    static object Describe(RxProperty p, DBObject? on, bool ofLinkedObject)
    {
        var (name, value_type, read_only) = (p.Name, p.TypeName, p.IsReadOnly(ofLinkedObject ? null : on));
        return on is not null && p.Text(on) is { } value_string ? new { name, value_type, read_only, value_string } : new { name, value_type, read_only };
    }

    [Op("inspect.value.to_string", "Text form of a value as AutoCAD writes it")]
    static object ValueText(Job job, string value = "AUTOCAD_MCP") => new { input = value, value_string = RxProperty.Text(value, out var value_type), value_type };

    [Op("extend.opm.get_manager", "Property engine state and property count of a class")]
    static object Manager(Job job, string @class = Entity) => Count("extend.opm.get_manager", @class);

    [Op("extend.opm.get_dispid", "Property engine state and property count of a class")]
    static object DispatchId(Job job, string @class = Entity) => Count("extend.opm.get_dispid", @class);

    static object Count(string op, string @class)
    {
        var (properties, members) = RxProperty.Declared(RxProperty.Class(@class));
        return new { op, @class, query_engine_available = RxProperty.HasEngine, property_count = properties.Length, member_count = members };
    }

    [Op("automate.property.set", "Set one property of an object by name", Writes = true)]
    static object Set(Job job, string handle, [Description("Name as inspect.entity.properties lists it, such as Thickness")] string property, [Description("What the value type of the property asks for: text, a number, true/false, x,y,z, a handle, a color, or the number or name of a choice")] string value)
    {
        var on = job.Open<DBObject>(handle, true);
        if (RxProperty.Find(on, property) is not { } p)
            throw new OpError("PROPERTY_NOT_FOUND", $"{on.GetRXClass().Name} has no property '{property}'", new { handle, property, found = false });
        var (read_only, passing) = (p.IsReadOnly(on), IsNeverStored(on, property));
        var before = p.Text(on);
        var (status, fault, meant) = on is Dimension && property == "DimBlockId" ? (ErrorStatus.NotApplicable, "AutoCAD empties this block before it draws the dimension into it", value)
            : read_only || passing ? (ErrorStatus.NotApplicable, null, value) : p.Set(on, value);
        if (status == ErrorStatus.OK && on is Dimension dimension) dimension.RecomputeDimensionBlock(true);
        if (status == ErrorStatus.OK)
        {
            Annotations.Measure(on);
            on.DowngradeOpen();
            on.UpgradeOpen();
        }
        var after = p.Text(on);
        var report = new Dictionary<string, object?>
        {
            ["handle"] = handle, ["property"] = property, ["found"] = true, ["read_only"] = read_only, ["value_type"] = p.TypeName,
            ["before"] = before ?? "", ["requested"] = value, ["after"] = after ?? "", ["set_status"] = (int)status
        };
        if (!read_only) report["marshalled"] = fault is null;
        if (fault is { Length: > 0 }) report["marshal_note"] = fault;
        var lost = passing ? $"AutoCAD does not store {property} in the drawing" : status == ErrorStatus.OK ? Lost() : null;
        report["staged_rolled_back"] = status != ErrorStatus.OK || lost is not null;
        if (lost is not null)
        {
            if (!passing && before is not null) p.Set(on, before);
            throw new OpError("PROPERTY_NOT_KEPT", lost, report);
        }
        if (status == ErrorStatus.OK) job.Promises.Add(on, property);
        return status == ErrorStatus.OK ? report
            : throw new OpError(Enum.IsDefined(status) ? status.ToString() : "SET_FAILED", fault is { Length: > 0 } ? fault : $"{property} ({p.TypeName}) was not set: {status}", report);

        string? Lost()
        {
            if (after is null) return $"{property} does not apply to {handle}: AutoCAD took the value and changed nothing";
            return after != before || after.Equals(meant, StringComparison.OrdinalIgnoreCase) ? null : $"AutoCAD left {property} of {handle} at {after}";
        }
    }

    static bool IsNeverStored(DBObject on, string property) => property switch
    {
        "HasSaveVersionOverride" => true,
        "DrawOrder" => on is Hatch,
        "Direction" => on is Light,
        "SplineFrame" => on is Spline,
        "CvHullDisplay" or "WireframeType" => on is NurbSurface,
        "RegenerateTableSuppressed" => on is Table,
        "ImageModified" or "UndoStoreSize" => on is RasterImageDef,
        "UserScale" => on is RasterVariables,
        "TabSelected" => on is Layout,
        "IsPaperspaceView" => on is ViewTableRecord,
        _ => false
    };
}
