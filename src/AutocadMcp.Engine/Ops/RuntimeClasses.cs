using System.Runtime.InteropServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;

namespace AutocadMcp.Engine.Ops;

sealed unsafe class RuntimeClass : IDisposable
{
    const string Core = "acdb26.dll";

    public RXClass Class { get; }

    public RuntimeClass(string name, Type parent, bool constructs = false, string? dxfName = null)
    {
        if (CustomObjects.Registered(name)) throw new OpError("NAME_ALREADY_REGISTERED", $"a class named {name} is already registered in AutoCAD");
        var made = newAcRxClass(name, RXObject.GetClass(parent).Name, (int)DwgVersion.Current, (int)MaintenanceReleaseVersion.ReleaseCurrent, 0, constructs ? &Construct : null, dxfName, "AutocadMcp", 0);
        if (made == 0) throw new OpError("NEWACRXCLASS_FAILED", $"AutoCAD did not register a class named {name}");
        BuildHierarchy();
        Class = (RXClass)RXObject.Create(made, false);
    }

    public void Dispose()
    {
        deleteAcRxClass(Class.UnmanagedObject);
        BuildHierarchy();
    }

    [UnmanagedCallersOnly] static nint Construct() => create(RXObject.GetClass(typeof(Xrecord)).UnmanagedObject);

    [DllImport(Core, EntryPoint = "?acrxBuildClassHierarchy@@YAXXZ")] public static extern void BuildHierarchy();
    [DllImport(Core, EntryPoint = "?newAcRxClass@@YAPEAVAcRxClass@@PEB_W0HHGP6APEAVAcRxObject@@XZ00P6AXPEBV1@AEAPEA_WH@Z@Z", CharSet = CharSet.Unicode)] static extern nint newAcRxClass(string name, string parent, int dwgVersion, int maintenance, ushort proxyFlags, delegate* unmanaged<nint> construct, string? dxfName, string application, nint translate);
    [DllImport(Core, EntryPoint = "?deleteAcRxClass@@YAXPEAVAcRxClass@@@Z")] static extern void deleteAcRxClass(nint made);
    [DllImport(Core, EntryPoint = "?create@AcRxClass@@QEAAPEAVAcRxObject@@XZ")] static extern nint create(nint of);
}

static class RuntimeClasses
{
    [DllImport("acdb26.dll", EntryPoint = "?acrxRegisterService@@YAPEAXPEB_W@Z", CharSet = CharSet.Unicode)] static extern nint acrxRegisterService(string name);

    [Op("extend.customclass.declare", "Register a class without a constructor, look it up and remove it")]
    static object Declare(Job job, string name = "AutocadMcp_declare") => Define("extend.customclass.declare", name);

    [Op("extend.customclass.define_nocons", "Register a class without a constructor, look it up and remove it")]
    static object DefineAbstract(Job job, string name = "AutocadMcp_define_nocons") => Define("extend.customclass.define_nocons", name);

    [Op("extend.customclass.define", "Register a class with a constructor, make an object with it and remove it")]
    static object Define(Job job, string name = "AutocadMcp_define") => Define("extend.customclass.define", name, true);

    [Op("extend.customclass.define_cons", "Register a class with a constructor, make an object with it and remove it")]
    static object DefineConstructed(Job job, string name = "AutocadMcp_define_cons") => Define("extend.customclass.define_cons", name, true);

    [Op("extend.customclass.define_dxf", "Register a class with a constructor and a DXF name, make an object with it and remove it")]
    static object DefineNamed(Job job, string name = "AutocadMcp_define_dxf") => Define("extend.customclass.define_dxf", name, true, name);

    static object Define(string variant, string name, bool constructs = false, string? dxfName = null)
    {
        Dictionary<string, object?> report;
        using (var made = new RuntimeClass(name, typeof(DBObject), constructs, dxfName))
        using (var instance = made.Class.Create())
            report = RuntimeTypes.Describe(made.Class).With(new
            {
                defined = true,
                variant,
                with_constructor = constructs,
                with_dxf_name = dxfName is not null,
                registered_in_dict = CustomObjects.Find(name) == made.Class,
                derived_from_acdbobject = made.Class.IsDerivedFrom(RXObject.GetClass(typeof(DBObject))),
                create_instance_ok = instance is not null
            });
        return report.With(new { unregistered_after = !CustomObjects.Registered(name) });
    }

    [Op("extend.customclass.unregister", "Register a class and check that removing it leaves nothing behind")]
    static object Unregister(Job job, string name = "AutocadMcp_unregister")
    {
        bool before;
        using (new RuntimeClass(name, typeof(DBObject))) before = CustomObjects.Registered(name);
        return new { name, registered_before = before, unregistered = !CustomObjects.Registered(name) };
    }

    [Op("extend.protocol.declare", "Register a protocol class, look it up and remove it")]
    static object DeclareProtocol(Job job, string name = "AutocadMcpProtocol")
    {
        bool registered, derived;
        using (var made = new RuntimeClass(name, typeof(RXObject)))
        {
            registered = CustomObjects.Find(name) == made.Class;
            derived = made.Class.IsDerivedFrom(RXObject.GetClass(typeof(RXObject)));
        }
        return new { declared = true, name, registered_in_dict = registered, derived_from_acrxobject = derived, unregistered_after = !CustomObjects.Registered(name) };
    }

    [Op("extend.protocol.attach", "Attach a temporary protocol to the record class, find it there and detach it")]
    static object Attach(Job job, string name = "AutocadMcpAttachX") => Exchange(name);

    [Op("extend.protocol.detach", "Attach a temporary protocol to the record class and check that detaching removes it")]
    static object Detach(Job job, string name = "AutocadMcpDetachX") => Exchange(name);

    static object Exchange(string name)
    {
        var host = CustomObjects.Record;
        using var protocol = new RuntimeClass(name, typeof(RXObject));
        var before = host.AddX(protocol.Class, protocol.Class);
        var found = host.QueryX(protocol.Class);
        var removed = host.DelX(protocol.Class);
        return new { name, host_class = host.Name, prev_x_present = before != 0, attached = found == protocol.Class.UnmanagedObject, detached = host.QueryX(protocol.Class) == 0, delx_returned_obj = removed != 0 };
    }

    [Op("extend.service.register", "Register a service name, check that AutoCAD finds it and remove it")]
    static object Service(Job job, string name = "AutocadMcpService")
    {
        var services = SystemObjects.ServiceDictionary;
        if (services.Contains(name)) throw new OpError("NAME_ALREADY_REGISTERED", $"a service named {name} is already registered in AutoCAD");
        var registered = acrxRegisterService(name);
        var found = services.Contains(name);
        services.Remove(name);
        return new { service = name, registered_before = false, register_returned = registered != 0, registered_after = found, unregistered_after = !services.Contains(name) };
    }
}
