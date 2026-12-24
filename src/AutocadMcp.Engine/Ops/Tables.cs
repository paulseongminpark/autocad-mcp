using System.Runtime.CompilerServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;

namespace AutocadMcp.Engine.Ops;

static class Tables
{
    public static Dictionary<string, object?> Upsert<T>(Job job, ObjectId tableId, string name, string after, Action<T, bool> set) where T : SymbolTableRecord, new()
    {
        if (name.Length == 0) throw new OpError("MISSING_ARG", "name is required");
        var table = job.Open<SymbolTable>(tableId, true);
        var created = !table.Has(name);
        var record = created ? new T { Name = name } : job.Open<T>(table[name], true);
        set(record, created);
        if (created)
        {
            table.Add(record);
            job.Tr.AddNewlyCreatedDBObject(record, true);
        }
        return new() { ["created"] = created, ["updated"] = !created, ["errorstatus"] = 0, ["name"] = name, [after] = table.Cast<ObjectId>().Count() };
    }

    public static ObjectId Find(Job job, ObjectId tableId, string name)
    {
        var table = job.Open<SymbolTable>(tableId);
        return name.Length > 0 && table.Has(name) ? table[name] : ObjectId.Null;
    }

    public static ObjectId Linetype(Job job, string name)
    {
        if (Find(job, job.Db.LinetypeTableId, name) is { IsNull: false } found) return found;
        try { job.Db.LoadLineTypeFile(name, "acad.lin"); }
        catch (Autodesk.AutoCAD.Runtime.Exception) { return ObjectId.Null; }
        return Find(job, job.Db.LinetypeTableId, name);
    }

    public static object? Lookup(Job job, ObjectId tableId, string name)
    {
        if (name.Length == 0) return null;
        var id = Find(job, tableId, name);
        return new { name, found = !id.IsNull, handle = id.IsNull ? null : id.Handle.ToString() };
    }

    public static OpError Fault(ErrorStatus status, string message, Func<int, object> report) => new(status.ToString(), message, report((int)status));

    public static string Given(string value, [CallerArgumentExpression(nameof(value))] string name = "") => value.Length > 0 ? value : throw new OpError("MISSING_ARG", $"{name} is empty");

    public static T Coded<T>(string code, Func<T> act)
    {
        try { return act(); }
        catch (Autodesk.AutoCAD.Runtime.Exception e) { throw new OpError(code, $"{e.ErrorStatus}: {e.Message}"); }
    }

    public static void Coded(string code, Action act) => Coded(code, () => { act(); return 0; });

    public static object Attempt(Action act, Func<int, object> report)
    {
        try { act(); }
        catch (Autodesk.AutoCAD.Runtime.Exception e) { throw Fault(e.ErrorStatus, e.Message, report); }
        return report(0);
    }
}
