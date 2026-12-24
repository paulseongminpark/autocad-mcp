using System.Runtime.InteropServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;

namespace AutocadMcp.Engine;

static class Listeners
{
    [DllImport(Libraries.Acdb, EntryPoint = "?addPersistentReactor@AcDbObject@@QEAA?AW4ErrorStatus@Acad@@VAcDbObjectId@@@Z")] static extern ErrorStatus Add(nint on, ObjectId listener);
    [DllImport(Libraries.Acdb, EntryPoint = "?removePersistentReactor@AcDbObject@@QEAA?AW4ErrorStatus@Acad@@VAcDbObjectId@@@Z")] static extern ErrorStatus Remove(nint on, ObjectId listener);

    public static ObjectId[] Of(DBObject one) => [.. (one.GetPersistentReactorIds() ?? []).Cast<ObjectId>().Where(id => !id.IsErased)];

    public static ErrorStatus Add(DBObject on, ObjectId listener) => Add(on.UnmanagedObject, listener);

    public static ErrorStatus Remove(DBObject on, ObjectId listener) => Remove(on.UnmanagedObject, listener);
}
