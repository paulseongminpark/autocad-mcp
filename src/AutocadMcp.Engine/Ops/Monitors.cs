using System.ComponentModel;
using System.Runtime.InteropServices;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using Application = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace AutocadMcp.Engine.Ops;

static class Monitors
{
    const string OnHelp = "false takes the monitor off and returns every count it held", ResetHelp = "Set the counts back to zero first", ProbeHelp = "Also cause one harmless event so that the count can be checked";
    const int NoProbe = 5000, ProbeDone = 5100, FileNameSlot = 7, TitleSlot = 17, Moved = Libraries.EditorReactorShift;

    static readonly Remembered
        Command = Words("last_command"), DrawingFile = Words("last_dwg_file"), Variable = Words("last_sysvar"),
        DocumentFile = new("last_document_file", 1, "", d => Ask(d, FileNameSlot)),
        DocumentTitle = new("last_document_title", 1, "", d => Ask(d, TitleSlot));

    static readonly ReactorMonitor Editor = new("AcEditorReactor", () => ((Dictionary)RXObject.Create(acrxSysRegistry(), false)).At("AcEditor").UnmanagedObject, 7, 8,
        new(58 + Moved, "unknown_commands", Words("last_unknown_command")),
        new(59 + Moved, "command_starts", Command),
        new(60 + Moved, "command_ends", Command),
        new(61 + Moved, "command_cancelled", Command),
        new(62 + Moved, "command_failed", Command),
        new(63 + Moved, "lisp_starts", Words("last_lisp")),
        new(64 + Moved, "lisp_ends"),
        new(65 + Moved, "lisp_cancelled"),
        new(66 + Moved, "dwg_open_begin", DrawingFile),
        new(67 + Moved, "dwg_open_end", DrawingFile),
        new(71 + Moved, "sysvar_changed", Variable, new("last_sysvar_change_success", 2, false, ok => (byte)ok != 0)),
        new(71 + Moved, "sysvar_changed_success") { When = a => (byte)a[2] != 0 },
        new(72 + Moved, "sysvar_will_change", Variable),
        new(84 + Moved, "pickfirst_modified"),
        new(85 + Moved, "layout_switched", Words("last_layout")),
        new(88 + Moved, "full_regen_ended"),
        new(91 + Moved, "double_clicks"),
        new(92 + Moved, "right_clicks"),
        new(98 + Moved, "doc_close_begin"),
        new(100 + Moved, "doc_close_will_start"),
        new(101 + Moved, "close_all_begin"),
        new(102 + Moved, "quit_begin"),
        new(104 + Moved, "quit_will_start"));

    static readonly ReactorMonitor Documents = new("AcApDocManagerReactor", acDocManagerPtr, 14, 15,
        new(7, "document_create_started", DocumentFile, DocumentTitle),
        new(8, "document_created", DocumentFile, DocumentTitle),
        new(9, "document_to_be_destroyed", DocumentFile, DocumentTitle),
        new(10, "document_destroyed", Words("last_destroyed_file")),
        new(11, "document_create_canceled", DocumentFile, DocumentTitle),
        new(12, "lockmode_will_change", DocumentFile, DocumentTitle, Words("last_global_command", 5)),
        new(13, "lockmode_vetoed", DocumentFile, DocumentTitle, Words("last_global_command", 2)),
        new(14, "lockmode_changed", DocumentFile, DocumentTitle, Words("last_global_command", 5)),
        new(15, "document_became_current", DocumentFile, DocumentTitle),
        new(16, "document_to_be_activated", DocumentFile, DocumentTitle),
        new(17, "document_to_be_deactivated", DocumentFile, DocumentTitle),
        new(18, "document_activation_modified"),
        new(19, "document_activated", DocumentFile, DocumentTitle),
        new(20, "title_updated", DocumentFile, DocumentTitle));

    static readonly ReactorMonitor LongTransactions = new("AcApLongTransactionReactor", acapLongTransactionManagerPtr, 11, 12,
        new(7, "begin_checkout"),
        new(8, "end_checkout"),
        new(9, "begin_checkin"),
        new(10, "end_checkin"),
        new(11, "abort_longtx"));

    static Remembered Words(string key, int argument = 1) => new(key, argument, "", text => Marshal.PtrToStringUni(text) ?? "");

    static unsafe string Ask(nint document, int slot) =>
        document == 0 ? "" : Marshal.PtrToStringUni((*(delegate* unmanaged<nint, nint>**)document)[slot](document)) ?? "";

    [Op("react.editor.command_monitor", "Count commands that start, end, fail or are cancelled in any drawing")]
    static object Commands(Job job, [Description(OnHelp)] bool enabled = true, [Description(ResetHelp)] bool reset = false, [Description(ProbeHelp)] bool execute = false) =>
        Watch(job, "react.editor.command_monitor", Editor, enabled, reset, execute, ["command_starts", "command_ends", "command_cancelled", "command_failed", "unknown_commands", "last_command", "last_unknown_command"], NoEvent);

    [Op("react.editor.lisp_monitor", "Count LISP expressions that start, end or are cancelled in any drawing")]
    static object Lisp(Job job, [Description(OnHelp)] bool enabled = true, [Description(ResetHelp)] bool reset = false, [Description(ProbeHelp)] bool execute = false) =>
        Watch(job, "react.editor.lisp_monitor", Editor, enabled, reset, execute, ["lisp_starts", "lisp_ends", "lisp_cancelled", "last_lisp"], NoEvent);

    [Op("react.editor.dwg_lifecycle", "Count drawings opened and closed, layouts switched and regenerations")]
    static object Drawings(Job job, [Description(OnHelp)] bool enabled = true, [Description(ResetHelp)] bool reset = false, [Description(ProbeHelp)] bool execute = false) =>
        Watch(job, "react.editor.dwg_lifecycle", Editor, enabled, reset, execute, ["dwg_open_begin", "dwg_open_end", "doc_close_begin", "doc_close_will_start", "close_all_begin", "quit_begin", "quit_will_start", "layout_switched", "full_regen_ended", "last_dwg_file", "last_layout"], NoEvent);

    [Op("react.editor.sysvar_monitor", "Count system variables that change")]
    static object Variables(Job job, [Description(OnHelp)] bool enabled = true, [Description(ResetHelp)] bool reset = false, [Description(ProbeHelp)] bool execute = false) =>
        Watch(job, "react.editor.sysvar_monitor", Editor, enabled, reset, execute, ["sysvar_will_change", "sysvar_changed", "sysvar_changed_success", "last_sysvar", "last_sysvar_change_success"], () =>
        {
            if (!execute) return NoEvent();
            const string name = "CMDECHO";
            var was = Convert.ToInt16(Application.GetSystemVariable(name));
            Application.SetSystemVariable(name, (short)(was == 0 ? 1 : 0));
            Application.SetSystemVariable(name, was);
            return new { probe_name = name, probe_attempted = true, probe_status = ProbeDone, probe_restore_status = ProbeDone };
        });

    [Op("react.editor.input_monitor", "Count selection changes, double clicks and right clicks")]
    static object Input(Job job, [Description(OnHelp)] bool enabled = true, [Description(ResetHelp)] bool reset = false, [Description(ProbeHelp)] bool execute = false)
    {
        var document = execute ? Needed(job) : null;
        return Watch(job, "react.editor.input_monitor", Editor, enabled, reset, execute, ["pickfirst_modified", "double_clicks", "right_clicks"], () =>
        {
            var first = document is not null ? job.ModelSpace().Cast<ObjectId>().Take(1).ToArray() : [];
            var found = first.Length > 0;
            if (found) document!.Editor.SetImpliedSelection(first);
            if (found) document!.Editor.SetImpliedSelection(Array.Empty<ObjectId>());
            var status = found ? ProbeDone : NoProbe;
            return new { probe_name = execute ? "pickfirst" : "none", probe_attempted = execute, probe_status = status, probe_restore_status = status, probe_found_entity = found, probe_freed_selection = found };
        });
    }

    [Op("react.docmanager.attach", "Start counting drawings that open, close, lock or become current")]
    static object DocumentsAttach(Job job, [Description(OnHelp)] bool enabled = true, [Description(ResetHelp)] bool reset = false, [Description(ProbeHelp)] bool execute = false) =>
        WatchDocuments(job, "react.docmanager.attach", enabled, reset, execute, false);

    [Op("react.docmanager.monitor", "Count drawings that open, close, lock or become current")]
    static object DocumentsMonitor(Job job, [Description(OnHelp)] bool enabled = true, [Description(ResetHelp)] bool reset = false, [Description(ProbeHelp)] bool execute = false) =>
        WatchDocuments(job, "react.docmanager.monitor", enabled, reset, execute, execute);

    static object WatchDocuments(Job job, string op, bool enabled, bool reset, bool execute, bool probe)
    {
        var current = Current?.UnmanagedObject ?? 0;
        var locked = probe ? Needed(job) : null;
        return Watch(job, op, Documents, enabled, reset, execute, [], () =>
        {
            locked?.LockDocument().Dispose();
            return new { probe_attempted = probe, probe_lock_status = probe ? 0 : -1, probe_unlock_attempted = probe };
        }).With(new { current_document_present = current != 0, current_document_file = Ask(current, FileNameSlot), current_document_title = Ask(current, TitleSlot) });
    }

    [Op("react.longtx.attach", "Start counting long transactions that check objects out and in")]
    static object LongAttach(Job job, [Description(OnHelp)] bool enabled = true, [Description(ResetHelp)] bool reset = false, bool execute = false) => WatchLong(job, "react.longtx.attach", enabled, reset, execute);

    [Op("react.longtx.monitor", "Count long transactions that check objects out and in")]
    static object LongMonitor(Job job, [Description(OnHelp)] bool enabled = true, [Description(ResetHelp)] bool reset = false, bool execute = false) => WatchLong(job, "react.longtx.monitor", enabled, reset, execute);

    static object WatchLong(Job job, string op, bool enabled, bool reset, bool execute)
    {
        var current = Current;
        var running = current is null ? ObjectId.Null : Application.LongTransactionManager.CurrentLongTransactionFor(current);
        return Watch(job, op, LongTransactions, enabled, reset, execute, [], NoEvent)
            .With(new { current_document_present = current is not null, current_long_transaction_present = !running.IsNull, current_long_transaction_handle = running });
    }

    static Document? Current => Application.DocumentManager.MdiActiveDocument;

    static Document Needed(Job job) => job.Host != "side_database" && Current is { } open ? open
        : throw new OpError(OpError.DocumentRequired, "this needs the drawing open as a document");

    static object NoEvent() => new { probe_name = "none", probe_attempted = false, probe_status = NoProbe, probe_restore_status = NoProbe };

    static Dictionary<string, object?> Watch(Job job, string op, ReactorMonitor monitor, bool enabled, bool reset, bool execute, string[] shown, Func<object> probe)
    {
        var changed = enabled ? monitor.Attach() : monitor.Detach();
        var report = new Dictionary<string, object?> { ["op"] = op, ["host_mode"] = job.Host, ["supported"] = true, ["enabled_requested"] = enabled, ["changed"] = changed, ["registered"] = monitor.Attached, ["execute_requested"] = execute };
        if (enabled)
        {
            if (reset) monitor.Reset();
            report.With(new { counters_reset = reset }).With(probe());
        }
        var seen = monitor.Seen.Where(s => !enabled || shown.Length == 0 || shown.Contains(s.Key)).ToArray();
        if (enabled) report["callback_fired"] = seen.Any(s => s.Value is int and > 0);
        foreach (var (key, value) in seen) report[key] = value;
        if (!enabled) monitor.Reset();
        return report;
    }

    [DllImport(Libraries.Acdb)] static extern nint acrxSysRegistry();
    [DllImport("accore.dll", EntryPoint = "?acDocManagerPtr@@YAPEAVAcApDocManager@@XZ")] static extern nint acDocManagerPtr();
    [DllImport("accore.dll", EntryPoint = "?acapLongTransactionManagerPtr@@YAPEAVAcApLongTransactionManager@@XZ")] static extern nint acapLongTransactionManagerPtr();
}
