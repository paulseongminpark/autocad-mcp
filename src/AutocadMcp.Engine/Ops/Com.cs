using System.Reflection;
using System.Runtime.InteropServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using Application = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace AutocadMcp.Engine.Ops;

static class Com
{
    [Op("automate.com.bridge_objectid", "Resolve a handle to its object and to the COM object that automation clients see")]
    static object Bridge(Job job, string handle = "") => Open(job, handle);

    [Op("automate.com.entity_helpers", "Resolve a handle to its object and to the COM object that automation clients see")]
    static object Helpers(Job job, string handle = "") => Open(job, handle);

    [Op("automate.com.hold_objectref", "Resolve a handle to its object and to the COM object that automation clients see")]
    static object Hold(Job job, string handle = "") => Open(job, handle);

    [Op("automate.com.objectid_from_iunknown", "Resolve a handle to its COM object and back to the object")]
    static object FromUnknown(Job job, string handle = "") => Open(job, handle);

    static object Open(Job job, string handle)
    {
        if (handle.Length == 0) handle = job.Db.CurrentSpaceId.Handle.ToString();
        if (!job.TryId(handle, out var id))
            return new { handle, resolved_objectid = false, object_opened = false, @class = "", is_entity = false, com_dispatch_exposed = false, errorstatus = (int)ErrorStatus.NullObjectId };
        var found = job.Open<DBObject>(id);
        var automation = found.AcadObject;
        try
        {
            return new
            {
                handle,
                resolved_objectid = true,
                object_opened = true,
                @class = found.GetRXClass().Name,
                is_entity = found is Entity,
                com_dispatch_exposed = false,
                com_object_name = automation.GetType().InvokeMember("ObjectName", BindingFlags.GetProperty, null, automation, null),
                com_objectid = DBObject.FromAcadObject(automation),
                errorstatus = 0
            };
        }
        finally { Marshal.ReleaseComObject(automation); }
    }

    [Op("automate.com.lock_document", "Lock the current drawing for writing and release it")]
    static object Lock(Job job)
    {
        if (job.Host == "side_database") throw new OpError("DOCUMENT_REQUIRED", "only a drawing open as a document can be locked");
        var document = Application.DocumentManager.MdiActiveDocument;
        using var held = document.LockDocument();
        return new { attempted = true, host_mode = job.Host, lock_mode = document.LockMode().ToString(), sendcommand_exposed = false, dwg_persisted = false };
    }
}
