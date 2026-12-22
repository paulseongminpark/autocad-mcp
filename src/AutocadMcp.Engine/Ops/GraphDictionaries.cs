using System.Text.Json;
using Autodesk.AutoCAD.DatabaseServices;

namespace AutocadMcp.Engine.Ops;

sealed class GraphDictionaries(Utf8JsonWriter w, GraphCoverage coverage)
{
    readonly List<(ObjectId Record, Handle Dictionary, string Key, bool Extension)> records = [];

    public void Write(Database db, IEnumerable<(Handle Owner, ObjectId Dictionary)> extensions)
    {
        using (w.List("dictionaries"))
        using (w.Object())
        {
            using var named = db.NamedObjectsDictionaryId.Read<DBDictionary>();
            w.Put("name", "ACAD_NAMED_OBJECTS");
            Entries(named, false);
        }
        using (w.List("extension_dictionaries"))
            foreach (var (owner, id) in extensions)
            {
                using var dictionary = id.Read<DBDictionary>();
                if (dictionary is null) continue;
                coverage["extension_dictionaries"]++;
                using (w.Object())
                {
                    w.Put("owner_handle", owner).Put("handle", dictionary.Handle);
                    Entries(dictionary, true);
                }
            }
        using (w.List("xrecords"))
            foreach (var record in records) Xrecord(record.Record, record.Dictionary, record.Key, record.Extension);
    }

    void Entries(DBDictionary? dictionary, bool extension)
    {
        using var _ = w.List("entries");
        if (dictionary is null) return;
        foreach (var entry in dictionary)
        {
            using var value = entry.Value.Read<DBObject>();
            if (value is Xrecord) records.Add((entry.Value, dictionary.Handle, entry.Key, extension));
            coverage[extension ? "extension_dictionary_entries" : "dictionary_entries"]++;
            using (w.Object())
            {
                w.Put("key", entry.Key).Put("value_handle", entry.Value);
                if (extension) w.Put("class_name", value?.GetRXClass().Name ?? "").Put("is_xrecord", value is Xrecord);
            }
        }
    }

    void Xrecord(ObjectId id, Handle dictionary, string key, bool extension)
    {
        using var record = id.Read<Xrecord>();
        using var data = record?.Data;
        var items = data?.AsArray() ?? [];
        Count("xrecords", 1);
        Count("xrecord_items", items.Length);
        using (w.Object())
        {
            w.Put("handle", id).Put("owner_handle", dictionary).Put("key", key).Put("item_count", items.Length);
            using (w.List("items"))
                foreach (var item in items) w.Add(item);
        }

        void Count(string name, int n)
        {
            coverage[name] += n;
            if (extension) coverage[$"extension_{name}"] += n;
        }
    }
}
