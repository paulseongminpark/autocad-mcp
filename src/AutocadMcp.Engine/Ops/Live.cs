using System.Text.Json;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using Application = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace AutocadMcp.Engine.Ops;

sealed class LineJig(Line line) : EntityJig(line)
{
    public Point3d To => line.EndPoint;
    Point3d next = line.EndPoint;

    protected override SamplerStatus Sampler(JigPrompts prompts)
    {
        var got = prompts.AcquirePoint(new JigPromptPointOptions("\nPoint: ")
        {
            BasePoint = line.StartPoint,
            UseBasePoint = true,
            UserInputControls = UserInputControls.Accept3dCoordinates | UserInputControls.NoZeroResponseAccepted | UserInputControls.NoNegativeResponseAccepted
        });
        if (got.Status != PromptStatus.OK) return SamplerStatus.Cancel;
        if (got.Value == next) return SamplerStatus.NoChange;
        next = got.Value;
        return SamplerStatus.OK;
    }

    protected override bool Update()
    {
        line.EndPoint = next;
        return true;
    }
}

static class Live
{
    public static bool Full { get; } = Path.GetFileNameWithoutExtension(Environment.ProcessPath)!.Equals("acad", StringComparison.OrdinalIgnoreCase);
    public static string Program => Full ? "full_autocad" : "coreconsole";

    [Op("live.reactor.enable", "Start counting the commands that start and end", Needs = Needs.Document)]
    static object ReactorOn(Job job)
    {
        var created = CommandReactor.Watch.Switch(true);
        return new { registered = CommandReactor.Watch.On, created, name = CommandReactor.Watch.Name };
    }

    [Op("live.reactor.disable", "Stop counting commands", Needs = Needs.Document)]
    static object ReactorOff(Job job)
    {
        var removed = CommandReactor.Watch.Switch(false);
        return new { registered = CommandReactor.Watch.On, removed, name = CommandReactor.Watch.Name };
    }

    [Op("inspect.reactor.registry", "Whether commands are being counted, and the counts", Needs = Needs.Document)]
    static object Reactors(Job job) => new
    {
        host = Program,
        registered = CommandReactor.Watch.On,
        count = CommandReactor.Watch.On ? 1 : 0,
        command_starts = CommandReactor.Starts,
        command_ends = CommandReactor.Ends,
        last_command = CommandReactor.Last,
        items = CommandReactor.Watch.On ? new[] { CommandReactor.Watch.Name } : []
    };

    [Op("live.selection.monitor.enable", "Start counting how often the selection changes", Needs = Needs.Document)]
    static object MonitorOn(Job job)
    {
        var created = SelectionMonitor.Watch.Switch(true);
        return new { registered = SelectionMonitor.Watch.On, created, name = SelectionMonitor.Watch.Name };
    }

    [Op("live.selection.monitor.disable", "Stop counting how often the selection changes", Needs = Needs.Document)]
    static object MonitorOff(Job job)
    {
        var removed = SelectionMonitor.Watch.Switch(false);
        return new { registered = SelectionMonitor.Watch.On, removed, name = SelectionMonitor.Watch.Name };
    }

    [Op("inspect.selection.monitor.registry", "Whether selection changes are being counted, and the counts", Needs = Needs.Document)]
    static object Selections(Job job) => new
    {
        host = Program,
        implemented = true,
        registered = SelectionMonitor.Watch.On,
        interactive_editor_required = true,
        live_events_supported = Full,
        pickfirst_modified = SelectionMonitor.Changes,
        command_ends = SelectionMonitor.Ends,
        items = SelectionMonitor.Watch.On ? new[] { SelectionMonitor.Watch.Name } : [],
        reason = Full ? "Full AutoCAD editor delivers interactive selection notifications"
            : "Core Console has no interactive pick UI, but programmatic pickfirst (acedSSSetFirst) still fires pickfirstModified -- see firing_report counts"
    };

    [Op("live.overrule.enable", "Start counting how often AutocadMcpProbe objects are opened and closed")]
    static object OverruleOn(Job job)
    {
        var created = ProbeOverrule.Switch(true);
        return new { registered = ProbeOverrule.On, created, name = ProbeOverrule.Name, target = ProbeOverrule.Target };
    }

    [Op("live.overrule.disable", "Stop counting how often AutocadMcpProbe objects are opened and closed")]
    static object OverruleOff(Job job)
    {
        var removed = ProbeOverrule.Switch(false);
        return new { registered = ProbeOverrule.On, removed, name = ProbeOverrule.Name, target = ProbeOverrule.Target };
    }

    [Op("inspect.overrule.registry", "Whether AutocadMcpProbe objects are being watched, and the counts")]
    static object Overruled(Job job) => new
    {
        host = Program,
        implemented = true,
        registered = ProbeOverrule.On,
        count = ProbeOverrule.On ? 1 : 0,
        global_overruling = Overrule.Overruling,
        target = ProbeOverrule.Target,
        open_calls = ProbeOverrule.Opens,
        close_calls = ProbeOverrule.Closes,
        items = ProbeOverrule.On ? new[] { ProbeOverrule.Name } : []
    };

    [Op("inspect.deep_native.firing_report", "Counts of commands, probe openings and selection changes together", Needs = Needs.Document)]
    static object Report(Job job) => new { reactor = Reactors(job), overrule = Overruled(job), selection_monitor = Selections(job) };

    [Op("extend.deep_native.firing_selftest", "Turn on every counter and set the probe and selection counters off once, making a probe when there is none", Writes = true, Needs = Needs.Document)]
    static object Fire(Job job)
    {
        CommandReactor.Watch.Switch(true);
        ProbeOverrule.Switch(true);
        SelectionMonitor.Watch.Switch(true);
        var probe = FirstProbe(job);
        var created = probe.IsNull;
        if (created)
        {
            using var tr = job.Db.TransactionManager.StartOpenCloseTransaction();
            Op.Find("extend.customclass.create").Run(new Job(job.Db, tr, job.Host), JsonSerializer.SerializeToElement(new { x = 150000, y = 350000, size = 3000 }));
            tr.Commit();
            probe = FirstProbe(job);
        }
        using (var tr = job.Db.TransactionManager.StartOpenCloseTransaction()) tr.GetObject(probe, OpenMode.ForRead);
        var editor = Application.DocumentManager.MdiActiveDocument.Editor;
        editor.SetImpliedSelection([probe]);
        return new
        {
            host_mode = Program,
            reactor_registered = CommandReactor.Watch.On,
            overrule_registered = ProbeOverrule.On,
            selection_monitor_registered = SelectionMonitor.Watch.On,
            probe_found_or_created = !probe.IsNull,
            probe_created = created,
            overrule_open_calls = ProbeOverrule.Opens,
            overrule_close_calls = ProbeOverrule.Closes,
            selmon_pickfirst_mods = SelectionMonitor.Changes,
            selmon_command_ends = SelectionMonitor.Ends,
            sssetfirst_ok = editor.SelectImplied().Value?.GetObjectIds().Contains(probe) == true
        };
    }

    static ObjectId FirstProbe(Job job)
    {
        using var tr = job.Db.TransactionManager.StartOpenCloseTransaction();
        return new Job(job.Db, tr, job.Host).ModelSpace().Cast<ObjectId>().FirstOrDefault(id => id.ObjectClass.Name == ProbeOverrule.Probe);
    }

    [Op("inspect.jig.host_support", "Whether this AutoCAD can drag a line and ask for a point")]
    static object JigSupport(Job job) => new
    {
        host = Program,
        implemented = true,
        supported = Full,
        interactive_editor_required = true,
        point_probe_operation = "live.jig.point_probe",
        reason = Full ? "Full AutoCAD has an editor interaction loop" : "Jigs require a full AutoCAD editor interaction loop, not Core Console batch execution"
    };

    [Op("live.jig.point_probe", "Drag a line from a point and return the point the person picks", Needs = Needs.Window)]
    static object Jig(Job job, [Also("base")] Point3d point = default)
    {
        using var line = new Line(point, point);
        var jig = new LineJig(line);
        var status = Application.DocumentManager.MdiActiveDocument.Editor.Drag(jig).Status;
        var picked = status == PromptStatus.OK;
        return new
        {
            host = Program,
            supported = true,
            jig = "AcEdJig",
            drag_status = (int)status,
            drag_status_name = status switch { PromptStatus.OK => "RTNORM", PromptStatus.Cancel => "RTCAN", PromptStatus.Error => "RTERROR", PromptStatus.None => "RTNONE", _ => status.ToString() },
            input_method = "EntityJig",
            fallback_used = !picked,
            @base = point,
            point = picked ? jig.To : point
        };
    }

    [Op("inspect.runtime.capabilities", "What this engine and this AutoCAD can do")]
    static object Capabilities(Job job)
    {
        static bool Has(string op) => Op.All.Any(o => o.Declared.Id == op);
        return new
        {
            host = Program,
            full_autocad_job = Full,
            active_document = Application.DocumentManager.MdiActiveDocument is not null,
            database_write = Op.All.Any(o => o.Declared.Writes),
            custom_entities = Has("extend.customclass.create"),
            custom_objects = Has("extend.customobject.create"),
            protocol_extensions = Has("inspect.protocol.queryx"),
            xrecords = Has("write.xrecord.set"),
            xdata = Has("write.xdata.set"),
            blocks = Has("write.block.insert"),
            layouts = Has("write.layout.create"),
            xrefs_inspect = Has("inspect.xref.list"),
            reactors = new { implemented = true, registered = CommandReactor.Watch.On },
            selection_monitor = new { implemented = true, registered = SelectionMonitor.Watch.On, live_events = "attended_only" },
            overrules = new { implemented = true, registered = ProbeOverrule.On },
            jigs = new { interactive = Full, implemented = true, reason = Full ? "Full AutoCAD has an editor interaction loop" : "Core Console has no interactive editor prompt loop" }
        };
    }
}
