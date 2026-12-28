using System.ComponentModel;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using static Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace AutocadMcp.Engine.Ops;

static class Documents
{
    const string Execute = "true does it, false only returns the contract";

    [Op("doc.current", "The document this job runs in", Needs = Needs.Document)]
    static object Current(Job job) => new { document_ptr = (long)Input.Document.UnmanagedObject, doc_present = true, file_name = Origin.Of(Input.Document.Database, Input.Document.Name), host_mode = job.Host };

    [Op("doc.lock", "Lock the document for writing and unlock it", Needs = Needs.Document)]
    static object Lock(Job job, [Description(Execute)] bool execute = false)
    {
        var document = Input.Document;
        var status = (int)(execute ? ErrorStatus.OK : ErrorStatus.NotApplicable);
        if (execute) document.LockDocument(DocumentLockMode.Write, null, null, false).Dispose();
        return new { document_ptr = (long)document.UnmanagedObject, execute_requested = execute, lock_status = status, unlock_status = status, locked_and_unlocked = execute };
    }

    [Op("doc.new", "Open a new drawing window from a template", Needs = Needs.Document)]
    static object New(Job job, [Description("Path of a .dwt; empty uses the default template")] string templatePath = "", [Description(Execute)] bool execute = false)
    {
        var opened = execute ? Open(job, all => all.AppContextNewDocument(templatePath)) : [];
        return new { execute_requested = execute, template_path = templatePath, create_status = (int)(execute ? ErrorStatus.OK : ErrorStatus.NotApplicable), host_mode = job.Host, opened };
    }

    [Op("doc.syncopen", "Open a drawing file in its own window", Needs = Needs.Document)]
    static object SyncOpen(Job job, [Description("Path of the .dwg to open")] string dwgPath = "", [Description(Execute)] bool execute = false)
    {
        var opened = execute ? Open(job, all =>
        {
            if (dwgPath.Length == 0) throw new OpError("MISSING_ARG", "dwg_path is required to open a drawing");
            if (!File.Exists(dwgPath)) throw new OpError("DRAWING_NOT_FOUND", dwgPath);
            all.AppContextOpenDocument(dwgPath);
        }) : [];
        return Input.Named(new { execute_requested = execute, dwg_path = dwgPath, acedSyncFileOpen_status = (int)(execute ? PromptStatus.OK : PromptStatus.None), host_mode = job.Host, opened });
    }

    static string[] Open(Job job, Action<DocumentCollection> open)
    {
        Input.Attended(job);
        var before = DocumentManager.Cast<Document>().Select(d => d.UnmanagedObject).ToHashSet();
        System.Exception? fault = null;
        DocumentManager.ExecuteInApplicationContext(_ =>
        {
            try { open(DocumentManager); }
            catch (System.Exception e) { fault = e; }
        }, null);
        if (fault is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(fault);
        return [.. DocumentManager.Cast<Document>().Where(d => !before.Contains(d.UnmanagedObject)).Select(d => d.Name)];
    }
}
