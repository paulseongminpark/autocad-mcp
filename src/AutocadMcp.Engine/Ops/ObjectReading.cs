using Autodesk.AutoCAD.DatabaseServices;
using AcadException = Autodesk.AutoCAD.Runtime.Exception;

namespace AutocadMcp.Engine.Ops;

public static class ObjectReading
{
    extension(Job job)
    {
        public Database Resolved()
        {
            if (job.Host != "side_database") return job.Db;
            var (tab, attached) = (job.Db.TileMode, ArchitecturalObjects.Attached(job.Db));
            if (ArchitecturalObjects.MayCome(job.Db)) ArchitecturalObjects.Load();
            job.Db.ResolveXrefs(false, true);
            if (job.OnlyReads && ArchitecturalObjects.Attached(job.Db) != attached) ArchitecturalObjects.GetReady(job.Db);
            if (job.Db.TileMode != tab) job.Db.TileMode = tab;
            return job.Db;
        }
    }

    extension(Database db)
    {
#pragma warning disable RS0030
        internal T OpenAndClose<T>(Func<Transaction, T> use)
        {
            using var tr = db.TransactionManager.StartOpenCloseTransaction();
            try { return use(tr); }
            finally { tr.Commit(); }
        }
#pragma warning restore RS0030

        internal void OpenAndClose(Action<Transaction> use) => db.OpenAndClose<object?>(tr => { use(tr); return null; });
    }

    extension(ObjectId id)
    {
        public T? Read<T>() where T : DBObject
        {
            if (id.IsNull) return null;
            try
            {
                var found = id.Open(OpenMode.ForRead);
                if (found is T wanted) return wanted;
                found.Dispose();
            }
            catch (AcadException) { }
            return null;
        }
    }

    extension(BlockReference insert)
    {
        public IEnumerable<ObjectId> Attributes => insert.AttributeCollection.Cast<ObjectId>().Where(id => !id.IsErased);
    }

    extension(DBDictionary? dictionary)
    {
        public T? Child<T>(string name) where T : DBObject => dictionary?.Contains(name) == true ? dictionary.GetAt(name).Read<T>() : null;
    }

    public static bool Ask<T>(Func<T> read, out T value)
    {
        try { value = read(); return true; }
        catch (AcadException) { value = default!; return false; }
    }
}
