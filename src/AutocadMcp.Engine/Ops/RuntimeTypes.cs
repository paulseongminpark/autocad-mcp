using System.ComponentModel;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;

namespace AutocadMcp.Engine.Ops;

static class RuntimeTypes
{
    const string ClassHelp = "Name of any class registered in AutoCAD, such as AcDbLine";

    public static Dictionary<string, object?> Describe(RXClass of) => new()
    {
        ["resolved"] = true,
        ["name"] = of.Name,
        ["dxf_name"] = of.DxfName ?? "",
        ["app_name"] = of.AppName ?? "",
        ["dwg_version"] = of.ClassVersion.Major,
        ["maint_version"] = of.ClassVersion.Minor,
        ["proxy_flags"] = of.ProxyFlags,
        ["parent"] = of.MyParent?.Name ?? ""
    };

    static RXClass Class(string name) => CustomObjects.Find(name) ?? throw new OpError("CLASS_NOT_RESOLVED", $"no class named {name} is registered in AutoCAD");

    static DBObject Open(Job job, string handle)
    {
        CustomObjects.TryLoad();
        return job.Open<DBObject>(handle);
    }

    [Op("inspect.runtime.desc", "What AutoCAD knows about a class: DXF name, application, version, proxy flags, parent")]
    static object Class(Job job, [Description(ClassHelp)] string @class = CustomObjects.ProbeName) => Describe(Class(@class)).With(new { requested = @class });

    [Op("extend.customobject.version", "Drawing version and proxy flags a class is registered with")]
    static object Version(Job job, [Description(ClassHelp)] string @class = CustomObjects.RecordName)
    {
        var of = Class(@class);
        return new { @class, dwg_version = of.ClassVersion.Major, maint_version = of.ClassVersion.Minor, proxy_flags = of.ProxyFlags };
    }

    [Op("inspect.runtime.isa", "Class of the object behind a handle")]
    static object IsA(Job job, string handle)
    {
        var o = Open(job, handle);
        var of = o.GetRXClass();
        return new { handle, isa = of.Name, dxf_name = of.DxfName ?? "", parent = of.MyParent?.Name ?? "", is_entity = o is Entity };
    }

    [Op("inspect.runtime.iskindof", "Whether the object behind a handle is of a class or derives from it")]
    static object IsKindOf(Job job, string handle, [Also("class"), Description(ClassHelp)] string @base = "AcDbEntity")
    {
        var wanted = Class(@base);
        var actual = Open(job, handle).GetRXClass();
        return new { handle, @base, actual = actual.Name, is_kind_of = actual.IsDerivedFrom(wanted) };
    }

    [Op("inspect.runtime.cast", "Which of the entity, custom and proxy classes the object behind a handle can be used as")]
    static object Cast(Job job, string handle)
    {
        var o = Open(job, handle);
        var actual = o.GetRXClass().Name;
        return new
        {
            handle,
            actual,
            cast_acdbentity = o is Entity,
            cast_autocad_mcpprobe = CustomObjects.IsProbe(o),
            cast_autocad_mcprecord = actual == CustomObjects.RecordName,
            cast_proxyentity = o is ProxyEntity,
            cast_proxyobject = o is ProxyObject
        };
    }

    [Op("inspect.proxy.detect", "Whether the object behind a handle is a proxy of a class AutoCAD does not have, and of which")]
    static object Proxy(Job job, string handle)
    {
        var o = Open(job, handle);
        var report = new Dictionary<string, object?> { ["handle"] = handle, ["is_proxy"] = o.IsAProxy, ["is_proxy_entity"] = o is ProxyEntity, ["is_proxy_object"] = o is ProxyObject };
        return o switch
        {
            ProxyEntity e => report.With(new { original_class = e.OriginalClassName, original_dxf = e.OriginalDxfName, proxy_flags = e.ProxyFlags }),
            ProxyObject p => report.With(new { original_class = p.OriginalClassName, original_dxf = p.OriginalDxfName, proxy_flags = p.ProxyFlags }),
            _ => report
        };
    }
}
