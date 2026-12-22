using System.ComponentModel;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using static Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace AutocadMcp.Engine.Ops;

static class Documents
{
    const string Execute = "true does it, false only returns the contract";

    [Op("doc.current", "The document this job runs in")]
    static object Current(Job job) => new { document_ptr = (long)Active.UnmanagedObject, doc_present = true, file_name = Active.Name, host_mode = job.Host };

    [Op("doc.lock", "Lock the document for writing and unlock it")]
    static object Lock(Job job, [Description(Execute)] bool execute = false)
    {
        var status = (int)(execute ? ErrorStatus.OK : ErrorStatus.NotApplicable);
        if (execute) Active.LockDocument(DocumentLockMode.Write, null, null, false).Dispose();
        return new { document_ptr = (long)Active.UnmanagedObject, execute_requested = execute, lock_status = status, unlock_status = status, locked_and_unlocked = execute };
    }

    [Op("doc.new", "Open a new drawing window from a template")]
    static object New(Job job, [Description("Path of a .dwt; empty uses the default template")] string templatePath = "", [Description(Execute)] bool execute = false)
    {
        var opened = execute ? Open(job, all => all.AppContextNewDocument(templatePath)) : [];
        return new { execute_requested = execute, template_path = templatePath, create_status = (int)(execute ? ErrorStatus.OK : ErrorStatus.NotApplicable), host_mode = job.Host, opened };
    }

    [Op("doc.syncopen", "Open a drawing file in its own window")]
    static object SyncOpen(Job job, [Description("Path of the .dwg to open")] string dwgPath = "", [Description(Execute)] bool execute = false)
    {
        var opened = execute ? Open(job, all => all.AppContextOpenDocument(dwgPath.Length > 0 ? dwgPath : throw new OpError("MISSING_ARG", "dwg_path is required to open a drawing"))) : [];
        return Input.Named(new { execute_requested = execute, dwg_path = dwgPath, acedSyncFileOpen_status = (int)(execute ? PromptStatus.OK : PromptStatus.None), host_mode = job.Host, opened });
    }

    static Document Active => DocumentManager.MdiActiveDocument;

    static string[] Open(Job job, Action<DocumentCollection> open)
    {
        Input.Attended(job);
        var before = Names();
        System.Exception? fault = null;
        DocumentManager.ExecuteInApplicationContext(_ =>
        {
            try { open(DocumentManager); }
            catch (System.Exception e) { fault = e; }
        }, null);
        if (fault is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(fault);
        return [.. Names().Except(before)];
    }

    static string[] Names() => [.. DocumentManager.Cast<Document>().Select(d => d.Name)];
}
