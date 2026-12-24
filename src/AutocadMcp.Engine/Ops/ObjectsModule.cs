using System.ComponentModel;
using System.Runtime.InteropServices;
using Autodesk.AutoCAD.ApplicationServices.Core;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;

namespace AutocadMcp.Engine.Ops;

static class ObjectsModule
{
    const int OnProxyOrCommandOrRequest = 0xD;

    [DllImport(Libraries.Acdb, EntryPoint = "?theEngine@AcRxMemberQueryEngine@@SAPEAV1@XZ")] static extern nint theEngine();
    [DllImport(Libraries.Acdb, EntryPoint = "?find@AcRxMemberQueryEngine@@QEBAPEAVAcRxMember@@PEBVAcRxObject@@PEB_WPEBVAcRxMemberQueryContext@@@Z", CharSet = CharSet.Unicode)] static extern nint find(nint engine, nint on, string member, nint context);

    static bool Attached => CustomObjects.Probe.QueryX(CustomObjects.Protocol) != 0;

    [Op("extend.module.entrypoint", "Load the custom object module and check what its entry point registered")]
    static object EntryPoint(Job job)
    {
        CustomObjects.Load();
        return new
        {
            module = Path.GetFileNameWithoutExtension(CustomObjects.ModulePath),
            entrypoint = "acrxEntryPoint",
            probe_class_live = CustomObjects.Registered(CustomObjects.ProbeName),
            record_class_live = CustomObjects.Registered(CustomObjects.RecordName),
            protocol_class_live = CustomObjects.Registered(CustomObjects.ProtocolName),
            protocol_attached = Attached
        };
    }

    [Op("extend.customclass.rxinit", "Check that the probe and record classes are registered under their parents")]
    static object Classes(Job job)
    {
        var (probe, record) = (CustomObjects.Probe, CustomObjects.Record);
        return new
        {
            autocad_mcpprobe_rxinit = CustomObjects.Registered(CustomObjects.ProbeName),
            autocad_mcpprobe_is_entity = probe.IsDerivedFrom(RXObject.GetClass(typeof(Entity))),
            autocad_mcpprobe_dxf = probe.DxfName,
            autocad_mcprecord_rxinit = CustomObjects.Registered(CustomObjects.RecordName),
            autocad_mcprecord_is_object = record.IsDerivedFrom(RXObject.GetClass(typeof(DBObject))),
            autocad_mcprecord_dxf = record.DxfName
        };
    }

    [Op("extend.object_enabler.build", "Rebuild AutoCAD's class tree and check that the custom classes are still in it")]
    static object Rebuild(Job job)
    {
        CustomObjects.Load();
        RuntimeClass.BuildHierarchy();
        var (probe, record) = (CustomObjects.Registered(CustomObjects.ProbeName), CustomObjects.Registered(CustomObjects.RecordName));
        return new { hierarchy_built = true, probe_resolves = probe, record_resolves = record, both_registered = probe && record };
    }

    [Op("extend.object_enabler.register_classes", "What AutoCAD knows about the custom classes")]
    static object Registered(Job job)
    {
        RXClass[] classes = [CustomObjects.Probe, CustomObjects.Record];
        return new { class_count = classes.Length, classes = classes.Select(RuntimeTypes.Describe), status_all_registered = classes.All(c => CustomObjects.Registered(c.Name)) };
    }

    [Op("extend.object_enabler.demand_register", "Registry values that let AutoCAD load the custom object module by itself; writes nothing")]
    static object DemandLoad(Job job,
        [Description("Must be the application name the classes are registered with")] string appName = "AutocadMcpObjects",
        [Description("Full path of the module; the one beside the engine when left out")] string? loaderPath = null,
        string description = "AutoCAD MCP custom objects",
        [Description("Release key such as R26.0; the running AutoCAD when left out")] string? rootVersion = null)
    {
        if (loaderPath is null) CustomObjects.Load();
        rootVersion ??= $"R{Application.Version.Major}.{Application.Version.Minor}";
        return new
        {
            mode = "registration_plan_only",
            mutation_allowed = false,
            registry_write_performed = false,
            canonical_deploy_performed = false,
            classes_registered_in_current_module = CustomObjects.TryLoad(),
            registry_plan = new Dictionary<string, object>
            {
                ["root"] = $@"HKLM\SOFTWARE\Autodesk\ObjectDBX\{rootVersion}\Applications\{appName}",
                ["DESCRIPTION"] = description,
                ["LOADER"] = loaderPath ?? CustomObjects.ModulePath,
                ["LOADCTRLS"] = OnProxyOrCommandOrRequest
            },
            safety = "install mutation requires explicit deploy packet; this handler only reports the plan"
        };
    }

    [Op("extend.protocol.query", "Whether the probe class carries its protocol")]
    static object Protocol(Job job) => new { protocol = CustomObjects.Protocol.Name, host_class = CustomObjects.Probe.Name, protocol_registered = CustomObjects.Registered(CustomObjects.ProtocolName), query_resolved = Attached, available = Attached };

    [Op("inspect.protocol.queryx", "Whether the probe class carries its protocol")]
    static object QueryX(Job job) => new { probe_protocol_available = Attached, protocol = CustomObjects.Protocol.Name };

    [Op("inspect.probe.property_count", "Whether the Size property of the probe class is registered for the Properties palette")]
    static object Properties(Job job)
    {
        using var probe = CustomObjects.CreateProbe(default, 1);
        var found = find(theEngine(), probe.UnmanagedObject, "Size", 0) != 0;
        return new { property_count = found ? 1 : 0, property = "Size", opm_registration = found, panel_display = "attended_only" };
    }

    [Op("extend.customentity.define", "Make a probe and report its class")]
    static object DefineProbe(Job job)
    {
        using var made = CustomObjects.CreateProbe(default, 1);
        return Compiled(CustomObjects.Probe, made);
    }

    [Op("extend.customobject.define", "Make a record and report its class")]
    static object DefineRecord(Job job)
    {
        using var made = CustomObjects.CreateRecord(17);
        return Compiled(CustomObjects.Record, made);
    }

    static object Compiled(RXClass of, DBObject made) => RuntimeTypes.Describe(of).With(new { @class = of.Name, compiled_custom_class = true, created_instance = true, type_check_ok = made.GetRXClass() == of });
}
