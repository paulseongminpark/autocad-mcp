using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using Exception = Autodesk.AutoCAD.Runtime.Exception;

namespace AutocadMcp.Engine.Ops;

static class Objects
{
    [Op("inspect.object.open", "Open one object for read and report its class and owner")]
    static object Inspect(Job job, [Also("object_handle")] string handle = "")
    {
        var found = Lookup(job, handle);
        return new { handle, found = !found.IsNull, opened = !found.IsNull, errorstatus = 0, @object = found.IsNull ? null : Values.Common(job.Open<DBObject>(found)) };
    }

    [Op("inspect.object.id", "Whether a handle resolves to an object of the drawing")]
    static object Id(Job job, [Also("object_handle")] string handle = "")
    {
        var found = Lookup(job, handle);
        return new { handle, resident = !found.IsNull, object_id_null = found.IsNull, resolved_handle = found };
    }

    [Op("inspect.object.handle", "Whether a handle reads back from its object as the same text")]
    static object Handle(Job job, [Also("object_handle")] string handle = "")
    {
        var found = Lookup(job, handle);
        var roundtrip = found.IsNull ? "" : job.Open<DBObject>(found).Handle.ToString();
        return new { handle, found = !found.IsNull, handle_roundtrip = roundtrip, matches = roundtrip == handle };
    }

    [Op("inspect.object.ext_dict", "Handle of the extension dictionary of one object")]
    static object ExtensionDictionary(Job job, [Also("object_handle")] string handle = "")
    {
        var found = Lookup(job, handle);
        var id = found.IsNull ? ObjectId.Null : job.Open<DBObject>(found).ExtensionDictionary;
        return new { handle, found = !found.IsNull, has_extension_dictionary = !id.IsNull, extension_dictionary_handle = OrNull(id) };
    }

    [Op("write.object.create_ext_dict", "Create the extension dictionary of one object if it has none", Writes = true)]
    static object CreateExtensionDictionary(Job job, [Also("object_handle")] string handle = "")
    {
        var target = Writable(job, handle);
        var existed = !target.ExtensionDictionary.IsNull;
        return Tables.Attempt(() => { if (!existed) target.CreateExtensionDictionary(); },
            status => new { created = !existed && status == 0, existed, errorstatus = status, handle, extension_dictionary_handle = OrNull(target.ExtensionDictionary) });
    }

    [Op("write.object.close", "Open one object for read and close it again", Writes = true)]
    static object Close(Job job, [Also("object_handle")] string handle = "") => Reopen(job, handle, OpenMode.ForRead, _ => { });

    [Op("write.object.downgrade_open", "Open one object for write, downgrade it to read, and close it", Writes = true)]
    static object Downgrade(Job job, [Also("object_handle")] string handle = "") => Reopen(job, handle, OpenMode.ForWrite, o => o.DowngradeOpen());

    [Op("write.object.upgrade_open", "Open one object for read, upgrade it to write, and close it", Writes = true)]
    static object Upgrade(Job job, [Also("object_handle")] string handle = "") => Reopen(job, handle, OpenMode.ForRead, o =>
    {
        o.UpgradeOpen();
        o.DowngradeOpen();
    });

    [Op("write.object.cancel", "Open one object for read and cancel the open", Writes = true)]
    static object Cancel(Job job, [Also("object_handle")] string handle = "")
    {
        var found = Lookup(job, handle);
        if (!found.IsNull) found.Open(OpenMode.ForRead).Cancel();
        return new { handle, found = !found.IsNull, cancelled = !found.IsNull, errorstatus = 0 };
    }

    [Op("transaction.manager.start", "Start and commit a nested transaction, counting the active ones")]
    static object Transact(Job job)
    {
        var manager = job.Db.TransactionManager;
        var own = manager.NumberOfActiveTransactions;
        int during;
        using (var nested = manager.StartTransaction())
        {
            during = manager.NumberOfActiveTransactions - own;
            nested.Commit();
        }
        return new { started = during == 1, errorstatus = 0, active_before = 0, active_during = during, active_after = manager.NumberOfActiveTransactions - own };
    }

    [Op("transaction.manager.get_object", "Open one object for read through a nested transaction")]
    static object GetObject(Job job, [Also("object_handle")] string handle = "")
    {
        var id = Required(job, handle);
        using var nested = job.Db.TransactionManager.StartTransaction();
        var common = Values.Common(nested.GetObject(id, OpenMode.ForRead));
        nested.Commit();
        return new { handle, opened = true, errorstatus = 0, @object = common };
    }

    public static ObjectId Required(Job job, string handle) => handle.Length > 0 ? job.Id(handle, "HANDLE_NOT_FOUND") : throw new OpError("MISSING_HANDLE", "handle is required");

    public static DBObject Writable(Job job, string handle)
    {
        var id = job.Editable(Required(job, handle));
        return Tables.Coded("OBJECT_OPEN_FAILED", () => job.Open<DBObject>(id, true));
    }

    static ObjectId Lookup(Job job, string handle)
    {
        if (handle.Length == 0) throw new OpError("MISSING_HANDLE", "handle is required");
        return job.TryId(handle, out var id) ? id : ObjectId.Null;
    }

    static string? OrNull(ObjectId id) => id.IsNull ? null : id.Handle.ToString();

    static object Reopen(Job job, string handle, OpenMode mode, Action<DBObject> act)
    {
        var id = Required(job, handle);
        DBObject? target = null;
        var opened = Status(() => target = id.Open(mode));
        var acted = target is null ? ErrorStatus.OK : Status(() => act(target));
        var closed = target is null ? ErrorStatus.OK : Status(target.Close);
        var worst = new[] { opened, acted, closed }.FirstOrDefault(s => s != ErrorStatus.OK);
        var report = new { handle, open_errorstatus = (int)opened, action_errorstatus = (int)acted, close_errorstatus = (int)closed, completed = worst == ErrorStatus.OK };
        return report.completed ? report : throw Tables.Fault(worst, $"could not reopen {handle}", _ => report);
    }

    static ErrorStatus Status(Action step)
    {
        try { step(); return ErrorStatus.OK; }
        catch (Exception e) { return e.ErrorStatus; }
    }
}
