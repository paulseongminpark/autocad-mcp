using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;

namespace AutocadMcp.Engine.Ops;

static class Dictionaries
{
    public const string Own = "AUTOCAD_MCP_NATIVE";
    const string Former = "ARIADNE_NATIVE";

    [Op("write.xrecord.set", "Store a text under a key of a named dictionary, as an xrecord", Writes = true)]
    static object SetRecord(Job job, string key, string value = "", string dictionary = Own) =>
        Tables.Attempt(() => Store(job, dictionary, key, value), status => new { written = status == 0, errorstatus = status, dictionary, key, value });

    [Op("write.dictionary.set", "Store a text under a key of the engine's own dictionary, as an xrecord", Writes = true)]
    static object SetEntry(Job job, string key, string value = "") =>
        Tables.Attempt(() => Store(job, Own, key, value), status => new { key, value, xrecord_set = status == 0, staged_rolled_back = false, errorstatus = status });

    [Op("inspect.xrecord.get", "Read the text stored under a key of a named dictionary")]
    static object GetRecord(Job job, string key, string dictionary = Own)
    {
        Tables.Given(key);
        if (dictionary == Own && !Holds(job, Own, key) && Holds(job, Former, key)) dictionary = Former;
        var named = Named(job, dictionary);
        var found = named?.Contains(key) == true;
        if (found && job.Tr.GetObject(named!.GetAt(key), OpenMode.ForRead) is not Xrecord)
            throw Tables.Fault(ErrorStatus.WrongObjectType, $"{dictionary}/{key} is not an xrecord", _ => new { found = false, dictionary, key, value = "" });
        var text = found ? job.Open<Xrecord>(named!.GetAt(key)).Data?.Cast<TypedValue>().FirstOrDefault(v => v.TypeCode == (int)DxfCode.Text).Value as string : null;
        return new { found = text is not null, dictionary, key, value = text ?? "" };
    }

    [Op("inspect.dictionary.named_objects", "Entries of the named objects dictionary, with the contents of its xrecords")]
    static object NamedObjects(Job job)
    {
        var root = job.Open<DBDictionary>(job.Db.NamedObjectsDictionaryId);
        var entries = Entries(root).ToArray();
        var xrecords = entries.Where(e => IsRecord(e.Value)).Select(e =>
        {
            var record = job.Open<Xrecord>(e.Value);
            var items = Values.Items(record.Data);
            return new { handle = record.Handle, owner_handle = root.Handle, key = e.Key, item_count = items.Length, items };
        }).ToArray();
        return new { handle = root.Handle, entry_count = entries.Length, xrecord_count = xrecords.Length, entries = Describe(root), xrecords };
    }

    [Op("inspect.dictionary.get", "Look up one entry of the named objects dictionary, or of the given dictionary")]
    static object Get(Job job, string key = "", string dictHandle = "")
    {
        if (key.Length == 0) throw new OpError("MISSING_KEY", "key is required");
        if (dictHandle.Length > 0) job.Id(dictHandle, "HANDLE_NOT_FOUND");
        var dictionary = dictHandle.Length > 0 ? job.Open<DBDictionary>(dictHandle, missing: "DICT_OPEN_FAILED") : job.Open<DBDictionary>(job.Db.NamedObjectsDictionaryId);
        var id = dictionary.Contains(key) ? dictionary.GetAt(key) : ObjectId.Null;
        var child = id.IsNull ? null : job.Open<DBObject>(id) as DBDictionary;
        return new
        {
            dictionary_handle = dictionary.Handle,
            key,
            found = !id.IsNull,
            value_handle = id,
            class_name = id.IsNull ? "" : id.ObjectClass.Name,
            is_dictionary = child is not null,
            entries = child is null ? null : Describe(child)
        };
    }

    public static IEnumerable<DBDictionaryEntry> Entries(DBDictionary dictionary)
    {
        foreach (DBDictionaryEntry entry in dictionary) yield return entry;
    }

    public static DBDictionary? Named(Job job, string name, bool create = false)
    {
        var root = job.Open<DBDictionary>(job.Db.NamedObjectsDictionaryId);
        if (root.Contains(name)) return job.Open<DBDictionary>(root.GetAt(name), create);
        if (!create) return null;
        var made = new DBDictionary();
        root.UpgradeOpen();
        root.SetAt(name, made);
        job.Tr.AddNewlyCreatedDBObject(made, true);
        return made;
    }

    static void Store(Job job, string dictionary, string key, string value)
    {
        Tables.Given(key);
        var named = Named(job, dictionary, true)!;
        using var text = new ResultBuffer(new TypedValue((int)DxfCode.Text, value));
        if (named.Contains(key))
        {
            var id = named.GetAt(key);
            if (!IsRecord(id)) throw new Autodesk.AutoCAD.Runtime.Exception(ErrorStatus.WrongObjectType, $"{dictionary}/{key} is a {id.ObjectClass.Name}, not an xrecord");
            job.Open<Xrecord>(id, true).Data = text;
            return;
        }
        var record = new Xrecord { Data = text };
        named.SetAt(key, record);
        job.Tr.AddNewlyCreatedDBObject(record, true);
    }

    static bool Holds(Job job, string dictionary, string key) => Named(job, dictionary)?.Contains(key) == true;

    static bool IsRecord(ObjectId id) => id.ObjectClass.Name == "AcDbXrecord";

    static object[] Describe(DBDictionary dictionary) => [.. Entries(dictionary).Select(e => new { key = e.Key, value_handle = e.Value, class_name = e.Value.ObjectClass.Name, is_xrecord = IsRecord(e.Value) })];
}
