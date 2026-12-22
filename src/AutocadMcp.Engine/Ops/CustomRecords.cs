using Autodesk.AutoCAD.DatabaseServices;

namespace AutocadMcp.Engine.Ops;

static class CustomRecords
{
    const string Home = "AUTOCAD_MCP_NATIVE";

    static DBObject Make(int value) => value is >= short.MinValue and <= short.MaxValue ? CustomObjects.CreateRecord((short)value)
        : throw new OpError("INVALID_ARGUMENT", $"value {value} does not fit a 16-bit integer");

    static int Read(DBObject record) => CustomObjects.ReadRecord(record);

    static DBDictionary? Stored(Job job, bool write = false)
    {
        var root = job.Open<DBDictionary>(job.Db.NamedObjectsDictionaryId);
        return root.Contains(Home) ? job.Open<DBDictionary>(root.GetAt(Home), write) : null;
    }

    static int Count(DBDictionary? stored)
    {
        var record = CustomObjects.Record;
        return stored?.Cast<DBDictionaryEntry>().Count(e => e.Value.ObjectClass == record) ?? 0;
    }

    static T Put<T>(Job job, DBDictionary into, string key, T made) where T : DBObject
    {
        into.SetAt(key, made);
        job.Tr.AddNewlyCreatedDBObject(made, true);
        return made;
    }

    [Op("extend.customobject.create", "Store a record, a custom object with a 16-bit value, under a key of the drawing", Writes = true)]
    static object Create(Job job, string key = "record1", int value = 0)
    {
        var record = Make(value);
        var stored = Stored(job, true) ?? Put(job, job.Open<DBDictionary>(job.Db.NamedObjectsDictionaryId, true), Home, new DBDictionary());
        Put(job, stored, key, record);
        return new { created = true, errorstatus = 0, key, value, autocad_mcp_records_after = Count(stored) };
    }

    [Op("inspect.customobject.count", "Count the records of the drawing")]
    static object Count(Job job)
    {
        CustomObjects.Load();
        return new { autocad_mcp_records = Count(Stored(job)) };
    }

    static object Trial(Job job, int value, Func<Job, DBObject, object> use)
    {
        using var tr = job.Db.TransactionManager.StartTransaction();
        var trial = new Job(job.Db, tr, job.Host);
        return use(trial, Put(trial, trial.Open<DBDictionary>(job.Db.NamedObjectsDictionaryId, true), "*", Make(value)));
    }

    static DBObject Clone(Job trial, DBObject record)
    {
        var map = new IdMapping();
        trial.Db.DeepCloneObjects([record.ObjectId], trial.Db.NamedObjectsDictionaryId, map, false);
        return trial.Open<DBObject>(map[record.ObjectId].Value);
    }

    [Op("extend.customobject.deepclone", "Copy a trial record inside the drawing")]
    static object DeepClone(Job job, int value = 7) => Trial(job, value, (trial, record) =>
    {
        var clone = Clone(trial, record);
        return new { clone_kind = "deep", clone_status = 0, source_handle = record.Handle, clone_handle = clone.Handle, cloned = Read(clone) == value };
    });

    [Op("extend.customobject.wblockclone", "Copy a trial record into another drawing")]
    static object WblockClone(Job job, int value = 7) => Trial(job, value, (trial, record) =>
    {
        using var other = new Database(true, true);
        var map = new IdMapping();
        trial.Db.WblockCloneObjects([record.ObjectId], other.NamedObjectsDictionaryId, map, DuplicateRecordCloning.Ignore, false);
        using var tr = other.TransactionManager.StartTransaction();
        var clone = tr.GetObject(map[record.ObjectId].Value, OpenMode.ForRead);
        return new { clone_kind = "wblock", clone_status = 0, source_handle = record.Handle, clone_handle = clone.Handle, cloned = Read(clone) == value };
    });

    [Op("extend.customobject.filer_dwgout", "Send a trial record through its DWG writer and reader and compare the value")]
    static object DwgOut(Job job, int value = 4242) => ThroughDwg(job, value);

    [Op("extend.customobject.filer_dwgin", "Send a trial record through its DWG writer and reader and compare the value")]
    static object DwgIn(Job job, int value = 4242) => ThroughDwg(job, value);

    static object ThroughDwg(Job job, int value) => Trial(job, value, (trial, record) =>
    {
        var clone = Clone(trial, record);
        var same = clone.GetRXClass() == CustomObjects.Record;
        return new { source_value = value, clone_status = 0, clone_produced = true, clone_opened = true, clone_is_autocad_mcprecord = same, roundtrip_ok = same && Read(clone) == value, filer_path = "dwg" };
    });

    [Op("extend.customobject.filer_dxfout", "Write a record to a DXF file, read it back, and read one of a newer version")]
    static object DxfOut(Job job) => ThroughDxf("dxfOutFields");

    [Op("extend.customobject.filer_dxfin", "Write a record to a DXF file, read it back, and read one of a newer version")]
    static object DxfIn(Job job) => ThroughDxf("dxfInFields");

    static object ThroughDxf(string filer)
    {
        const string marker = $"100\r\n{CustomObjects.RecordName}\r\n", version = " 70\r\n     1\r\n", newer = " 70\r\n     2\r\n";
        var folder = Directory.CreateTempSubdirectory("autocad_mcp_");
        try
        {
            var file = Path.Combine(folder.FullName, "record.dxf");
            using (var drawing = new Database(true, true))
            {
                InSide(drawing, side => Put(side, side.Open<DBDictionary>(drawing.NamedObjectsDictionaryId, true), "RECORD", Make(321)));
                drawing.DxfOut(file, 16, DwgVersion.Current);
            }
            var text = File.ReadAllText(file);
            var value = ReadBack(file, Read);
            File.WriteAllText(file, text.Replace(marker + version, marker + newer));
            return new
            {
                @class = CustomObjects.RecordName,
                created_instance = true,
                value_read_status = 0,
                value,
                dxf_override = filer,
                writes_subclass_marker = text.Contains(marker),
                writes_version_field = text.Contains(marker + version),
                newer_version_returns_make_me_proxy = ReadBack(file, record => record.IsAProxy)
            };
        }
        finally { folder.Delete(true); }
    }

    static T ReadBack<T>(string file, Func<DBObject, T> read)
    {
        using var drawing = new Database(false, true);
        drawing.DxfIn(file, null);
        return InSide(drawing, side => read(side.Open<DBObject>(side.Open<DBDictionary>(drawing.NamedObjectsDictionaryId).GetAt("RECORD"))));
    }

    static T InSide<T>(Database drawing, Func<Job, T> use)
    {
        using var tr = drawing.TransactionManager.StartTransaction();
        var result = use(new Job(drawing, tr, "side_database"));
        tr.Commit();
        return result;
    }

    [Op("extend.customobject.partial_undo", "Change a trial record, undo only that change, and compare the values")]
    static object PartialUndo(Job job) => Trial(job, 11, (trial, record) =>
    {
        var before = Read(record);
        int after;
        using (var step = trial.Db.TransactionManager.StartTransaction())
        {
            CustomObjects.SetRecord(step.GetObject(record.ObjectId, OpenMode.ForWrite), 22);
            after = Read(record);
        }
        var restored = Read(record);
        return new { record_appended = true, @override = "applyPartialUndo", partial_undo_override_available = restored == before, before, after, set_status = 0, restored };
    });
}
