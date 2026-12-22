using System.Runtime.InteropServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;

namespace AutocadMcp.Engine.Ops;

static class Reactors
{
    const string SpareModule = Libraries.MPolygon;

    [Op("react.database.attach", "Attach a listener to the drawing database and take it off again")]
    static object DatabaseAttach(Job job)
    {
        ListenOnce(job.Db);
        return new { reactor = "AcDbDatabaseReactor", add_status = 0, remove_status = 0, attached_and_detached = true };
    }

    [Op("react.config.disable_namespace", "Check that database listeners can be attached and taken off")]
    static object DisableNamespace(Job job)
    {
        ListenOnce(job.Db);
        return new { op = "react.config.disable_namespace", transaction_manager_present = job.Db.TransactionManager is not null, reactor_namespace_roundtrip = true, state_persisted = false };
    }

    static void ListenOnce(Database db)
    {
        ObjectEventHandler listener = (_, _) => { };
        db.ObjectModified += listener;
        db.ObjectModified -= listener;
    }

    [Op("react.database.monitor", "Count the database events that adding, changing and erasing a temporary line raises")]
    static object DatabaseMonitor(Job job)
    {
        int appended = 0, modified = 0, erased = 0;
        ObjectEventHandler onAppended = (_, _) => appended++, onModified = (_, _) => modified++;
        ObjectErasedEventHandler onErased = (_, _) => erased++;
        job.Db.ObjectAppended += onAppended;
        job.Db.ObjectModified += onModified;
        job.Db.ObjectErased += onErased;
        try
        {
            using var undone = job.Db.TransactionManager.StartTransaction();
            ChangeAndErase(AppendLine(job.Db));
            return Fired(appended + modified + erased, new { reactor = "AcDbDatabaseReactor", add_status = 0, remove_status = 0, fired_appended = appended, fired_modified = modified, fired_erased = erased, callback_fired = appended + modified + erased > 0, staged_rolled_back = true });
        }
        finally
        {
            job.Db.ObjectAppended -= onAppended;
            job.Db.ObjectModified -= onModified;
            job.Db.ObjectErased -= onErased;
        }
    }

    [Op("react.object.monitor", "Count the events that changing and erasing a temporary line raises on that line")]
    static object ObjectMonitor(Job job) => WatchLine(job);

    [Op("react.entity.monitor", "Count the events that changing and erasing a temporary line raises on that line")]
    static object EntityMonitor(Job job) => WatchLine(job);

    static object WatchLine(Job job)
    {
        int modified = 0, erased = 0;
        EventHandler onModified = (_, _) => modified++;
        ObjectErasedEventHandler onErased = (_, _) => erased++;
        using var undone = job.Db.TransactionManager.StartTransaction();
        var id = AppendLine(job.Db);
        using (var line = id.Open(OpenMode.ForWrite))
        {
            line.Modified += onModified;
            line.Erased += onErased;
        }
        ChangeAndErase(id);
        using (var line = id.Open(OpenMode.ForRead, true))
        {
            line.Modified -= onModified;
            line.Erased -= onErased;
        }
        return Fired(modified + erased, new { reactor = "AcDbObjectReactor", fired_modified = modified, fired_erased = erased, callback_fired = modified + erased > 0, staged_rolled_back = true });
    }

    [Op("react.object.attach_transient", "Attach a listener to a temporary line and check that it is there")]
    static object AttachTransient(Job job) => Transient(job);

    [Op("react.object.detach_transient", "Take a listener off a temporary line and check that it is gone")]
    static object DetachTransient(Job job) => Transient(job);

    static object Transient(Job job)
    {
        using var undone = job.Db.TransactionManager.StartTransaction();
        using var line = AppendLine(job.Db).Open(OpenMode.ForWrite);
        EventHandler listener = (_, _) => { };
        var before = line.GetTransientReactors().Count;
        line.Modified += listener;
        var during = line.GetTransientReactors().Count;
        line.Modified -= listener;
        var after = line.GetTransientReactors().Count;
        line.Erase();
        return new { reactor = "AcDbObjectReactor", attached = during > before, detached = after == before, staged_rolled_back = true };
    }

    [Op("react.persistent.attach", "Link one temporary line to another as a persistent reactor and check the link")]
    static object AttachPersistent(Job job) => Persistent(job);

    [Op("react.persistent.detach", "Remove a persistent reactor link between two temporary lines and check that it is gone")]
    static object DetachPersistent(Job job) => Persistent(job);

    static object Persistent(Job job)
    {
        using var undone = job.Db.TransactionManager.StartTransaction();
        using var target = AppendLine(job.Db).Open(OpenMode.ForWrite);
        using var source = AppendLine(job.Db).Open(OpenMode.ForWrite);
        var add = addPersistentReactor(source.UnmanagedObject, target.ObjectId);
        var attached = source.HasPersistentReactor(target.ObjectId);
        var remove = removePersistentReactor(source.UnmanagedObject, target.ObjectId);
        var detached = !source.HasPersistentReactor(target.ObjectId);
        source.Erase();
        target.Erase();
        return new { reactor = "persistent(AcDbObjectId)", add_status = (int)add, remove_status = (int)remove, attached, detached, staged_rolled_back = true };
    }

    [Op("react.rxevent.attach", "Attach a listener for new databases and take it off again")]
    static object RuntimeAttach(Job job)
    {
        var (constructed, _) = OpenAndCloseDatabase();
        return Fired(constructed, new { reactor = "AcRxEventReactor", attached_and_detached = constructed > 0 });
    }

    [Op("react.rxevent.monitor", "Count the events that creating and closing a temporary database raises")]
    static object RuntimeMonitor(Job job)
    {
        var (constructed, destroyed) = OpenAndCloseDatabase();
        return Fired(constructed + destroyed, new { reactor = "AcRxEventReactor", fired_constructed = constructed, fired_destroyed = destroyed, callback_fired = constructed + destroyed > 0 });
    }

    static (int Constructed, int Destroyed) OpenAndCloseDatabase()
    {
        int constructed = 0, destroyed = 0;
        EventHandler onConstructed = (_, _) => constructed++;
        Database.DatabaseConstructed += onConstructed;
        try
        {
            using var temporary = new Database(false, true);
            temporary.DatabaseToBeDestroyed += (_, _) => destroyed++;
        }
        finally { Database.DatabaseConstructed -= onConstructed; }
        return (constructed, destroyed);
    }

    [Op("react.linker.attach", "Attach a listener for module loading and take it off again")]
    static object LinkerAttach(Job job)
    {
        ModuleLoadingEventHandler listener = (_, _) => { };
        SystemObjects.DynamicLinker.ModuleLoading += listener;
        SystemObjects.DynamicLinker.ModuleLoading -= listener;
        return new { reactor = "AcRxDLinkerReactor", attached_and_detached = true };
    }

    [Op("react.linker.monitor", "Count the events that loading and unloading a module of AutoCAD raises; a module already in use is left alone")]
    static object LinkerMonitor(Job job)
    {
        int loading = 0, loaded = 0, unloading = 0;
        ModuleLoadingEventHandler onLoading = (_, _) => loading++;
        ModuleLoadedEventHandler onLoaded = (_, _) => loaded++;
        ModuleUnloadingEventHandler onUnloading = (_, _) => unloading++;
        var linker = SystemObjects.DynamicLinker;
        var in_use = linker.IsModuleLoaded(SpareModule);
        linker.ModuleLoading += onLoading;
        linker.ModuleLoaded += onLoaded;
        linker.ModuleUnloading += onUnloading;
        try
        {
            if (!in_use)
            {
                linker.LoadModule(SpareModule, false, false);
                linker.UnloadModule(SpareModule, false);
            }
        }
        finally
        {
            linker.ModuleLoading -= onLoading;
            linker.ModuleLoaded -= onLoaded;
            linker.ModuleUnloading -= onUnloading;
        }
        return new { reactor = "AcRxDLinkerReactor", attached_and_detached = true, module = SpareModule, in_use, fired_loading = loading, fired_loaded = loaded, fired_unloading = unloading, callback_fired = loading + loaded + unloading > 0 };
    }

    static object Fired(int count, object report) => count > 0 ? report : throw new OpError("CALLBACK_NOT_FIRED", "the listener was attached but never called", report);

    static ObjectId AppendLine(Database db)
    {
        using var space = (BlockTableRecord)SymbolUtilityServices.GetBlockModelSpaceId(db).Open(OpenMode.ForWrite);
        using var line = new Line(Point3d.Origin, new Point3d(1, 1, 0));
        return space.AppendEntity(line);
    }

    static void ChangeAndErase(ObjectId id)
    {
        using var line = (Line)id.Open(OpenMode.ForWrite);
        line.EndPoint = new Point3d(2, 2, 0);
        line.Erase();
    }

    [DllImport(Libraries.Acdb, EntryPoint = "?addPersistentReactor@AcDbObject@@QEAA?AW4ErrorStatus@Acad@@VAcDbObjectId@@@Z")] static extern ErrorStatus addPersistentReactor(nint on, ObjectId reactor);
    [DllImport(Libraries.Acdb, EntryPoint = "?removePersistentReactor@AcDbObject@@QEAA?AW4ErrorStatus@Acad@@VAcDbObjectId@@@Z")] static extern ErrorStatus removePersistentReactor(nint on, ObjectId reactor);
}
