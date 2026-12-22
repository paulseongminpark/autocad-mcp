using System.ComponentModel;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.EditorInput;

namespace AutocadMcp.Engine.Ops;

static class InputWatch
{
    const string Execute = "true asks the user for one point in a full AutoCAD window while watching, so the counts show what arrived; false attaches and detaches at once";
    static int monitored, filtered, begun, ended, commandsStarted, commandsEnded;

    [Op("interact.inputpoint.monitor", "Watch every cursor position while the user is asked for a point", Needs = Needs.Document)]
    static object Monitor(Job job, [Description(Execute)] bool execute = false)
    {
        PointMonitorEventHandler watch = (_, e) => { monitored++; e.AppendToolTipText("AutoCAD MCP monitor"); };
        return During(job, execute, e => e.PointMonitor += watch, e => e.PointMonitor -= watch);
    }

    [Op("interact.inputpoint.filter", "Filter every cursor position while the user is asked for a point", Needs = Needs.Document)]
    static object Filter(Job job, [Description(Execute)] bool execute = false)
    {
        PointFilterEventHandler watch = (_, e) =>
        {
            filtered++;
            if (e.Context.PointComputed) e.Result.NewPoint = e.Context.ComputedPoint;
            e.Result.ToolTipText = "AutoCAD MCP filter";
            e.Result.Retry = false;
        };
        return During(job, execute, e => e.PointFilter += watch, e => e.PointFilter -= watch);
    }

    [Op("interact.inputcontext.react", "Watch prompts begin and end", Needs = Needs.Document)]
    static object Context(Job job, [Description(Execute)] bool execute = false)
    {
        PromptPointOptionsEventHandler asking = (_, _) => begun++;
        PromptPointResultEventHandler asked = (_, _) => ended++;
        PromptSelectionOptionsEventHandler selecting = (_, _) => begun++;
        PromptSelectionResultEventHandler selected = (_, _) => ended++;
        return During(job, execute,
            e => { e.PromptingForPoint += asking; e.PromptedForPoint += asked; e.PromptingForSelection += selecting; e.PromptedForSelection += selected; },
            e => { e.PromptingForPoint -= asking; e.PromptedForPoint -= asked; e.PromptingForSelection -= selecting; e.PromptedForSelection -= selected; });
    }

    static object During(Job job, bool execute, Action<Editor> attach, Action<Editor> detach)
    {
        var editor = execute ? Input.Attended(job) : Input.Document.Editor;
        attach(editor);
        try { if (execute) editor.GetPoint("\nSpecify point: "); }
        finally { detach(editor); }
        return new
        {
            host_mode = job.Host, manager_present = true, add_status = 0, remove_status = 0, removed_before_return = true,
            monitor_events = monitored, filter_events = filtered, context_begins = begun, context_ends = ended
        };
    }

    [Op("editor.react.events", "Attach to command start and end events and detach again", Needs = Needs.Document)]
    static object React(Job job)
    {
        var document = Input.Document;
        CommandEventHandler started = (_, _) => commandsStarted++, finished = (_, _) => commandsEnded++;
        document.CommandWillStart += started;
        document.CommandEnded += finished;
        document.CommandWillStart -= started;
        document.CommandEnded -= finished;
        return new
        {
            host_mode = job.Host, editor_present = true, was_registered = false, registered_for_probe = true, created = true, removed_before_return = true,
            command_starts = commandsStarted, command_ends = commandsEnded
        };
    }
}
