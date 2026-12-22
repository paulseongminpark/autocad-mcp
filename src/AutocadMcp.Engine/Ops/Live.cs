using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using Application = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace AutocadMcp.Engine.Ops;

static class CommandReactor
{
    public const string Name = "AutocadMcpEditorReactor";
    public static bool On { get; private set; }
    public static int Starts { get; private set; }
    public static int Ends { get; private set; }
    public static string Last { get; private set; } = "";

    public static bool Switch(bool on)
    {
        if (on == On) return false;
        var documents = Application.DocumentManager;
        if (on) documents.DocumentCreated += Created; else documents.DocumentCreated -= Created;
        foreach (Document document in documents) Watch(document, on);
        On = on;
        return true;
    }

    static void Created(object? sender, DocumentCollectionEventArgs e) => Watch(e.Document, true);

    static void Watch(Document document, bool on)
    {
        document.CommandWillStart -= Started;
        document.CommandEnded -= Ended;
        if (!on) return;
        document.CommandWillStart += Started;
        document.CommandEnded += Ended;
    }

    static void Started(object? sender, CommandEventArgs e) => (Starts, Last) = (Starts + 1, e.GlobalCommandName);
    static void Ended(object? sender, CommandEventArgs e) => (Ends, Last) = (Ends + 1, e.GlobalCommandName);
}

sealed class ProbeOverrule : ObjectOverrule
{
    public const string Probe = "AutocadMcpProbe";
    public const string Name = "AutocadMcpObjectOverrule";
    public const string Target = $"AcDbEntity with {Probe} predicate";
    static (ProbeOverrule Rule, RXClass Class)? hung;

    public static bool On => hung is not null;
    public static int Opens { get; private set; }
    public static int Closes { get; private set; }

    public static bool Switch(bool on)
    {
        if (on == On) return false;
        if (hung is { } old)
        {
            RemoveOverrule(old.Class, old.Rule);
            hung = null;
            return true;
        }
        var rule = new ProbeOverrule();
        rule.SetCustomFilter();
        var target = ProbeClass();
        AddOverrule(target, rule, true);
        Overruling = true;
        hung = (rule, target);
        return true;
    }

    static RXClass ProbeClass() => SystemObjects.ClassDictionary.Contains(Probe) ? (RXClass)SystemObjects.ClassDictionary[Probe] : GetClass(typeof(Entity));

    public override bool IsApplicable(RXObject subject) => subject.GetRXClass().Name == Probe;
    public override void Open(DBObject o, OpenMode mode) { Opens++; base.Open(o, mode); }
    public override void Close(DBObject o) { Closes++; base.Close(o); }
}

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
    static bool Full(Job job) => job.Host == "full_autocad";

    static string Reason(Job job, string console) => job.Host switch
    {
        "full_autocad" => "Full AutoCAD has an editor interaction loop",
        "side_database" => "The job works on a side database, not on a drawing open in an editor",
        _ => console
    };

    [Op("live.reactor.enable", "Start counting the commands that start and end")]
    static object ReactorOn(Job job)
    {
        var created = CommandReactor.Switch(true);
        return new { registered = CommandReactor.On, created, name = CommandReactor.Name };
    }

    [Op("live.reactor.disable", "Stop counting commands")]
    static object ReactorOff(Job job)
    {
        var removed = CommandReactor.Switch(false);
        return new { registered = CommandReactor.On, removed, name = CommandReactor.Name };
    }

    [Op("inspect.reactor.registry", "Whether commands are being counted, and the counts")]
    static object Reactors(Job job) => new
    {
        host = job.Host,
        registered = CommandReactor.On,
        count = CommandReactor.On ? 1 : 0,
        command_starts = CommandReactor.Starts,
        command_ends = CommandReactor.Ends,
        last_command = CommandReactor.Last,
        items = CommandReactor.On ? new[] { CommandReactor.Name } : []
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
        host = job.Host,
        implemented = true,
        registered = ProbeOverrule.On,
        count = ProbeOverrule.On ? 1 : 0,
        global_overruling = Overrule.Overruling,
        target = ProbeOverrule.Target,
        open_calls = ProbeOverrule.Opens,
        close_calls = ProbeOverrule.Closes,
        items = ProbeOverrule.On ? new[] { ProbeOverrule.Name } : []
    };

    [Op("inspect.jig.host_support", "Whether this AutoCAD can drag a line and ask for a point")]
    static object JigSupport(Job job) => new
    {
        host = job.Host,
        implemented = true,
        supported = Full(job),
        interactive_editor_required = true,
        point_probe_operation = "live.jig.point_probe",
        reason = Reason(job, "Jigs require a full AutoCAD editor interaction loop, not Core Console batch execution")
    };

    [Op("live.jig.point_probe", "Drag a line from a point and return the point the person picks")]
    static object Jig(Job job, [Also("base")] Point3d point = default)
    {
        if (job.Host == "side_database") throw new OpError("DOCUMENT_REQUIRED", "a jig needs the drawing open as a document");
        if (!Full(job))
            return new { host = job.Host, supported = false, interactive_editor_required = true, reason = "AcEdJig drag requires the full AutoCAD editor interaction loop" };
        using var line = new Line(point, point);
        var jig = new LineJig(line);
        var status = Application.DocumentManager.MdiActiveDocument.Editor.Drag(jig).Status;
        var picked = status == PromptStatus.OK;
        return new
        {
            host = job.Host,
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
            host = job.Host,
            full_autocad_job = Full(job),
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
            reactors = new { implemented = true, registered = CommandReactor.On },
            selection_monitor = new { implemented = Has("live.selection.monitor.enable"), registered = false, live_events = "attended_only" },
            overrules = new { implemented = true, registered = ProbeOverrule.On },
            jigs = new { interactive = Full(job), implemented = true, reason = Reason(job, "Core Console has no interactive editor prompt loop") }
        };
    }
}
