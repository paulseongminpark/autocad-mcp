using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using Application = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace AutocadMcp.Engine.Ops;

sealed class DocumentWatch(string name, Action<Document> attach, Action<Document> detach)
{
    public string Name => name;
    public bool On { get; private set; }

    public bool Switch(bool on)
    {
        if (on == On) return false;
        var documents = Application.DocumentManager;
        if (on) documents.DocumentCreated += Created; else documents.DocumentCreated -= Created;
        foreach (Document document in documents) (on ? attach : detach)(document);
        On = on;
        return true;
    }

    void Created(object? sender, DocumentCollectionEventArgs e) => attach(e.Document);
}

static class CommandReactor
{
    public static DocumentWatch Watch { get; } = new("AutocadMcpEditorReactor",
        d => { d.CommandWillStart += Started; d.CommandEnded += Ended; },
        d => { d.CommandWillStart -= Started; d.CommandEnded -= Ended; });

    public static int Starts { get; private set; }
    public static int Ends { get; private set; }
    public static string Last { get; private set; } = "";

    static void Started(object? sender, CommandEventArgs e) => (Starts, Last) = (Starts + 1, e.GlobalCommandName);
    static void Ended(object? sender, CommandEventArgs e) => (Ends, Last) = (Ends + 1, e.GlobalCommandName);
}

static class SelectionMonitor
{
    public static DocumentWatch Watch { get; } = new("AutocadMcpSelectionMonitor",
        d => { d.ImpliedSelectionChanged += Changed; d.CommandEnded += Ended; },
        d => { d.ImpliedSelectionChanged -= Changed; d.CommandEnded -= Ended; });

    public static int Changes { get; private set; }
    public static int Ends { get; private set; }

    static void Changed(object? sender, EventArgs e) => Changes++;
    static void Ended(object? sender, CommandEventArgs e) => Ends++;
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
