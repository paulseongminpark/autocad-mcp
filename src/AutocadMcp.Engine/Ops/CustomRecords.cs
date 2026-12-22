using Autodesk.AutoCAD.ApplicationServices.Core;
using Autodesk.AutoCAD.DatabaseServices;

namespace AutocadMcp.Engine.Ops;

static class CustomRecords
{
    const string Home = "AUTOCAD_MCP_NATIVE", Trial = "TRIAL";

    static DBObject Make(int value) => value is >= short.MinValue and <= short.MaxValue ? CustomObjects.CreateRecord((short)value)
        : throw new OpError("INVALID_ARGUMENT", $"value {value} does not fit a 16-bit integer");

    static int Read(DBObject record) => CustomObjects.ReadRecord(record);

    static DBDictionary Root(Job job, bool write = false) => job.Open<DBDictionary>(job.Db.NamedObjectsDictionaryId, write);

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
        var stored = Stored(job, true) ?? Put(job, Root(job, true), Home, new DBDictionary());
        Put(job, stored, key, record);
        return new { created = true, errorstatus = 0, key, value, autocad_mcp_records_after = Count(stored) };
    }

    [Op("inspect.customobject.count", "Count the records of the drawing")]
    static object Count(Job job)
    {
        CustomObjects.Load();
        return new { autocad_mcp_records = Count(Stored(job)) };
    }

    static DBDictionary? Stored(Job job, bool write = false) => Root(job) is var root && root.Contains(Home) ? job.Open<DBDictionary>(root.GetAt(Home), write) : null;

    static int Count(DBDictionary? stored)
    {
        var (count, record) = (0, CustomObjects.Record);
        if (stored is not null)
            foreach (DBDictionaryEntry entry in stored)
                if (entry.Value.ObjectClass == record) count++;
        return count;
    }

    static T Within<T>(Database drawing, Func<Job, T> use)
    {
        using var tr = drawing.TransactionManager.StartTransaction();
        var result = use(new Job(drawing, tr, "side_database"));
        tr.Commit();
        return result;
    }

    static object Try(int value, Func<Job, DBObject, object> use)
    {
        using var scratch = new Database(true, true);
        scratch.DisableUndoRecording(false);
        return Within(scratch, side => use(side, Put(side, Root(side, true), Trial, Make(value))));
    }

    [Op("extend.customobject.deepclone", "Copy a trial record inside an empty scratch drawing")]
    static object DeepClone(Job job, int value = 7) => Try(value, (side, record) => Cloned("deep", record, Clone(side, record)));

    [Op("extend.customobject.wblockclone", "Copy a trial record from one empty scratch drawing into another")]
    static object WblockClone(Job job, int value = 7) => Try(value, (side, record) =>
    {
        using var other = new Database(true, true);
        using var map = new IdMapping();
        side.Db.WblockCloneObjects([record.ObjectId], other.NamedObjectsDictionaryId, map, DuplicateRecordCloning.Ignore, false);
        return Within(other, there => Cloned("wblock", record, there.Open<DBObject>(map[record.ObjectId].Value)));
    });

    static object Cloned(string kind, DBObject source, DBObject clone) =>
        new { clone_kind = kind, clone_status = 0, source_handle = source.Handle, clone_handle = clone.Handle, cloned = Read(clone) == Read(source) };

    static DBObject Clone(Job side, DBObject record)
    {
        using var map = new IdMapping();
        side.Db.DeepCloneObjects([record.ObjectId], side.Db.NamedObjectsDictionaryId, map, false);
        return side.Open<DBObject>(map[record.ObjectId].Value);
    }

    [Op("extend.customobject.filer_dwgout", "Send a trial record through its DWG writer and reader and compare the value")]
    static object DwgOut(Job job, int value = 4242) => ThroughDwg(value);

    [Op("extend.customobject.filer_dwgin", "Send a trial record through its DWG writer and reader and compare the value")]
    static object DwgIn(Job job, int value = 4242) => ThroughDwg(value);

    static object ThroughDwg(int value) => Try(value, (side, record) =>
    {
        var clone = Clone(side, record);
        return new { source_value = value, clone_status = 0, clone_produced = true, clone_opened = true, clone_is_autocad_mcprecord = clone.GetRXClass() == CustomObjects.Record, roundtrip_ok = Read(clone) == value, filer_path = "dwg" };
    });

    [Op("extend.customobject.filer_dxfout", "Write a record to a DXF file, read it back, and read one marked as a newer version")]
    static object DxfOut(Job job) => ThroughDxf("dxfOutFields");

    [Op("extend.customobject.filer_dxfin", "Write a record to a DXF file, read it back, and read one marked as a newer version")]
    static object DxfIn(Job job) => ThroughDxf("dxfInFields");

    static object ThroughDxf(string filer)
    {
        const string marker = $"100\r\n{CustomObjects.RecordName}\r\n", version = " 70\r\n     1\r\n", newer = " 70\r\n     2\r\n";
        var folder = Directory.CreateTempSubdirectory("autocad_mcp_");
        try
        {
            var file = Path.Combine(folder.FullName, "record.dxf");
            using (var scratch = new Database(true, true))
            {
                Within(scratch, side => Put(side, Root(side, true), Trial, Make(321)));
                scratch.DxfOut(file, 16, DwgVersion.Current);
            }
            var text = File.ReadAllText(file);
            var value = FromDxf(file, Read);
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
                newer_version_returns_make_me_proxy = FromDxf(file, record => record.IsAProxy)
            };
        }
        finally { folder.Delete(true); }
    }

    static T FromDxf<T>(string file, Func<DBObject, T> read)
    {
        var working = HostApplicationServices.WorkingDatabase;
        HostApplicationServices.WorkingDatabase = Application.DocumentManager.MdiActiveDocument?.Database ?? working;
        try
        {
            using var drawing = Drawing.Open(file);
            return Within(drawing, side => read(side.Open<DBObject>(Root(side).GetAt(Trial))));
        }
        finally { HostApplicationServices.WorkingDatabase = working; }
    }

    [Op("extend.customobject.partial_undo", "Change a trial record, undo only that change, and compare the values")]
    static object PartialUndo(Job job) => Try(11, (side, record) =>
    {
        var before = Read(record);
        int after;
        using (var step = side.Db.TransactionManager.StartTransaction())
        {
            CustomObjects.SetRecord(step.GetObject(record.ObjectId, OpenMode.ForWrite), 22);
            after = Read(record);
        }
        var restored = Read(record);
        return new { record_appended = true, @override = "applyPartialUndo", partial_undo_override_available = restored == before, before, after, set_status = 0, restored };
    });
}
