using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using AutocadMcp.Engine;
using Autodesk.AutoCAD.ApplicationServices.Core;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;

[assembly: CommandClass(typeof(AutocadMcp.Compare.Watch))]

namespace AutocadMcp.Compare;

public static unsafe class Watch
{
    [DllImport("accore.dll", CallingConvention = CallingConvention.Cdecl)] static extern nint acdbEntGetX(long* ename, nint apps);
    [DllImport(Libraries.Acdb, EntryPoint = "?acdbGetAdsName@@YA?AW4ErrorStatus@Acad@@AEAY01_JVAcDbObjectId@@@Z", CallingConvention = CallingConvention.Cdecl)] static extern int acdbGetAdsName(long* ename, ObjectId id);
    [DllImport(Libraries.Acdb, EntryPoint = "?acdbSetDbmod@@YAHPEAVAcDbDatabase@@H@Z", CallingConvention = CallingConvention.Cdecl)] static extern int acdbSetDbmod(nint database, int modified);

    static readonly PropertyInfo[] Variables = [.. typeof(Database).GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p.CanRead && p.GetIndexParameters().Length == 0 && (p.PropertyType.IsPrimitive || p.PropertyType.IsEnum || p.PropertyType == typeof(string) || p.PropertyType == typeof(ObjectId) || p.PropertyType == typeof(Point3d) || p.PropertyType == typeof(Point2d) || p.PropertyType == typeof(Vector3d)))];

    const string Nothing = "COMPARE_NOTHING";

    [CommandMethod("COMPARE_KEEP", CommandFlags.Modal)]
    public static void Keep() => acdbSetDbmod(Application.DocumentManager.MdiActiveDocument.Database.UnmanagedObject, 0);

    [CommandMethod(Nothing, CommandFlags.Modal)]
    public static void End() { }

    [CommandMethod("COMPARE_CASES", CommandFlags.Modal | CommandFlags.UsePickSet | CommandFlags.Redraw)]
    public static void Cases()
    {
        var document = Application.DocumentManager.MdiActiveDocument;
        var engine = AppDomain.CurrentDomain.GetAssemblies().First(a => a.GetName().Name == "AutocadMcp.Engine");
        var answer = engine.GetType("AutocadMcp.Engine.Session")!.GetMethod("Answer")!;
        var open = engine.GetType("AutocadMcp.Engine.Drawing")!.GetMethod("Open")!;
        object?[] usual = [.. open.GetParameters().Skip(1).Select(p => p.DefaultValue)];
        foreach (var line in File.ReadLines((string)document.GetLispSymbol("COMPARE_LIST")))
        {
            var (folder, drawing) = (line.Split('|')[0], line.Split('|')[1]);
            try { One(folder, drawing.Length == 0 ? null : (Database)open.Invoke(null, [drawing, .. usual])!); }
            catch (System.Exception failure) { File.WriteAllText(Path.Combine(folder, "failure.txt"), failure.ToString()); }
        }

        void One(string folder, Database? opened)
        {
            using var beside = opened;
            var (before, db) = (HostApplicationServices.WorkingDatabase, opened ?? document.Database);
            HostApplicationServices.WorkingDatabase = db;
            try
            {
                var (header, added, touched) = (Header(db), new HashSet<long>(), new SortedSet<long>());
                void Note(DBObject o) { if (!o.ObjectId.IsNull) touched.Add(o.Handle.Value); }
                ObjectEventHandler appended = (_, e) => { Note(e.DBObject); if (!e.DBObject.ObjectId.IsNull) added.Add(e.DBObject.Handle.Value); };
                ObjectEventHandler modified = (_, e) => Note(e.DBObject);
                ObjectErasedEventHandler erased = (_, e) => Note(e.DBObject);
                db.ObjectAppended += appended;
                db.ObjectModified += modified;
                db.ObjectErased += erased;
                using (var closings = new Closings(document))
                {
                    using (var reply = File.Create(Path.Combine(folder, "answer.json")))
                        answer.Invoke(null, [File.ReadAllText(Path.Combine(folder, "order.json")), reply, null]);
                    if (closings.Left.Count > 0) File.WriteAllLines(Path.Combine(folder, "left.txt"), closings.Left);
                }
                db.ObjectAppended -= appended;
                db.ObjectModified -= modified;
                db.ObjectErased -= erased;
                Write(folder, new
                {
                    header = Header(db).Where(v => header.GetValueOrDefault(v.Key) != v.Value).ToDictionary(v => v.Key, v => JsonElement.Parse(v.Value)),
                    objects = Objects(db, added, touched)
                });
            }
            finally { HostApplicationServices.WorkingDatabase = before; }
            if (beside is not null) document.Editor.Command(Nothing);
        }
    }

    static void Write(string folder, object state) => File.WriteAllBytes(Path.Combine(folder, "state.json"), JsonSerializer.SerializeToUtf8Bytes(state));

    static Dictionary<string, object> Objects(Database db, HashSet<long> added, SortedSet<long> touched)
    {
        var objects = new Dictionary<string, object>();
        foreach (var handle in touched)
            if (!db.TryGetObjectId(new Handle(handle), out var id) || id.IsErased) { if (!added.Contains(handle)) objects[handle.ToString("X")] = "erased"; }
            else if (id.ObjectClass.Name != "AcDbFontTableRecord") objects[handle.ToString("X")] = new { @class = id.ObjectClass.Name, dxf = Groups(id) };
        return objects;
    }

    public static object Groups(ObjectId id)
    {
        var ename = stackalloc long[2];
        if (acdbGetAdsName(ename, id) != 0) return "no ename";
        using var every = new ResultBuffer(new TypedValue((int)LispDataType.Text, "*"));
        var chain = acdbEntGetX(ename, every.UnmanagedObject);
        if (chain == 0) return "no data";
        var broken = id.ObjectClass.Name == "AcDbArcDimension";
        var data = ResultBuffer.Create(chain, !broken);
        var groups = new List<(short Code, object? Value)>();
        foreach (var value in data)
        {
            if (value.TypeCode is -1 or -2) continue;
            groups.Add((value.TypeCode, Plain(value.Value)));
            if (broken && value.TypeCode == 17) break;
        }
        if (broken) GC.SuppressFinalize(data); else data.Dispose();
        SortUnorderedLists(groups);
        return groups.Select(g => new Dictionary<string, object?> { [g.Code.ToString()] = g.Value });
    }

    static void SortUnorderedLists(List<(short Code, object? Value)> groups)
    {
        var from = -1;
        for (var i = 0; i < groups.Count; i++)
            if (groups[i] is (102, "{BLKREFS" or "{ACAD_REACTORS")) from = i + 1;
            else if (from >= 0 && groups[i] is (102, "}"))
            {
                groups.Sort(from, i - from, Comparer<(short, object? Value)>.Create((a, b) => string.CompareOrdinal(a.Value as string, b.Value as string)));
                from = -1;
            }
    }

    static object? Plain(object? v) => v switch
    {
        null or string or bool or byte or short or int or long => v,
        double d => double.IsFinite(d) ? d : d.ToString(CultureInfo.InvariantCulture),
        Point3d p => new[] { Plain(p.X), Plain(p.Y), Plain(p.Z) },
        Point2d p => new[] { Plain(p.X), Plain(p.Y) },
        Vector3d p => new[] { Plain(p.X), Plain(p.Y), Plain(p.Z) },
        ObjectId id => id.IsNull ? "#0" : "#" + id.Handle,
        byte[] b => Convert.ToHexString(b),
        _ => Convert.ToString(v, CultureInfo.InvariantCulture)
    };

    static Dictionary<string, string> Header(Database db)
    {
        var values = new Dictionary<string, string>();
        foreach (var p in Variables)
            try { values[p.Name] = JsonSerializer.Serialize(Plain(p.GetValue(db))); }
            catch (TargetInvocationException) { }
        try
        {
            var i = db.SummaryInfo;
            values["Summary"] = JsonSerializer.Serialize(new[] { i.Title, i.Subject, i.Author, i.Keywords, i.Comments, i.LastSavedBy, i.RevisionNumber, i.HyperlinkBase });
        }
        catch (Autodesk.AutoCAD.Runtime.Exception) { }
        return values;
    }
}
