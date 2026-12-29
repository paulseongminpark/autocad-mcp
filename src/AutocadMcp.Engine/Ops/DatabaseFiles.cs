using System.Reflection;
using Autodesk.AutoCAD.ApplicationServices.Core;
using Autodesk.AutoCAD.DatabaseServices;
using AutocadMcp.Ir;
using Exception = Autodesk.AutoCAD.Runtime.Exception;

namespace AutocadMcp.Engine.Ops;

static class DatabaseFiles
{
    static readonly HashSet<string> Copies = new(StringComparer.OrdinalIgnoreCase);

    [Op("inspect.database.read_dwg", "Read another drawing file without opening it, and count its model space entities")]
    static object ReadDwg(Job job, [Also("input_path", "dwg_path", "dxf_path", "out", "output_path", "output")] string path = "")
    {
        using var side = Read(job, path);
        return new { read = true, path, modelspace_entities = Count(side) };
    }

    [Op("inspect.database.read_dwg_handle", "Read another drawing file without opening it, and look up one handle in it")]
    static object ReadDwgHandle(Job job, [Also("input_path", "dwg_path", "dxf_path", "out", "output_path", "output")] string path = "", [Also("object_handle")] string handle = "")
    {
        using var side = Read(job, path);
        if (handle.Length == 0) throw new OpError("MISSING_HANDLE", "handle is required");
        var found = new Job(side, null!, job.Host).TryId(handle, out var id);
        return new { read = true, path, modelspace_entities = Count(side), handle, found, resolved_handle = found ? id.Handle.ToString() : "" };
    }

    [Op("inspect.database.dxf_in", "Read a DXF file into a new in-memory drawing, and count its model space entities")]
    static object DxfIn(Job job, [Also("input_path", "dwg_path", "dxf_path", "out", "output_path", "output")] string path = "")
    {
        Needed(path);
        using var side = job.Empty(false);
        return Tables.Attempt(() => Drawing.ReadDxf(side, path), status => new { dxf_in = status == 0, errorstatus = status, path, modelspace_entities = status == 0 ? Count(side) : 0 });
    }

    [Op("inspect.database.flush_input", "Load everything still pending from the drawing file, and let go of the file")]
    static object FlushInput(Job job) => Tables.Attempt(() => job.Db.CloseInput(true), status => new { flushed = status == 0, errorstatus = status, staged_db_only = true });

    [Op("inspect.database.summaryinfo", "Drawing properties: title, author, keywords, custom fields")]
    static object Summary(Job job)
    {
        var info = job.Db.SummaryInfo;
        var custom = new List<object>();
        for (var i = info.CustomProperties; i.MoveNext();) custom.Add(new { key = i.Key, value = i.Value });
        return new
        {
            title = info.Title,
            subject = info.Subject,
            author = info.Author,
            keywords = info.Keywords,
            comments = info.Comments,
            last_saved_by = info.LastSavedBy,
            revision_number = info.RevisionNumber,
            hyperlink_base = info.HyperlinkBase,
            custom_count = custom.Count,
            custom
        };
    }

    [Op("inspect.database.sysvar", "Drawing units and identity, and optionally the value of one system variable")]
    static object Sysvar(Job job, string name = "") => new
    {
        lunits = job.Db.Lunits,
        insunits = (int)job.Db.Insunits,
        measurement = (int)job.Db.Measurement,
        fingerprint_guid = job.Db.FingerprintGuid,
        name,
        value = name.Length > 0 ? Setting(job, name) : null
    };

    [Op("transform.database.save_as", "Save a copy of the drawing as DWG", Writes = true, Settles = true)]
    static object SaveAs(Job job, [Also("output_path", "output")] string @out = "", string inputPath = "", bool overwrite = false) =>
        Save(job, job.Db, @out, inputPath, overwrite, path => Dwg(job.Db, path));

    [Op("transform.database.save_as_simple", "Save a copy of the drawing as DWG", Writes = true, Settles = true)]
    static object SaveAsSimple(Job job, [Also("output_path", "output")] string @out = "", string inputPath = "", bool overwrite = false) => SaveAs(job, @out, inputPath, overwrite);

    [Op("transform.database.dxf_out", "Save a copy of the drawing as DXF", Writes = true, Settles = true)]
    static object DxfOut(Job job, [Also("output_path", "output")] string @out = "", string inputPath = "", bool overwrite = false) =>
        Save(job, job.Db, @out, inputPath, overwrite, path =>
        {
            job.Db.DxfOut(path, 16, DwgVersion.Current);
            if (OleFrameRecords.Unreadable(path) is { } reason) Warnings.Add(reason);
        });

    [Op("transform.database.wblock", "Copy the whole drawing into a new one, and save it when out is given")]
    static object Wblock(Job job, [Also("output_path", "output")] string @out = "", bool overwrite = false)
    {
        using var copy = job.CopyOf(job.Db);
        if (@out.Length > 0) Save(job, copy, @out, "", overwrite, path => Dwg(copy, path));
        return new { wblock_ok = true, errorstatus = 0, cloned_modelspace_entities = Count(copy), output_saved = @out.Length > 0 };
    }

    [Op("transform.database.wblock_clone", "Copy objects into the model space of a new drawing, and save it when out is given", Writes = true, Settles = true)]
    static object WblockClone(Job job, string[]? handles = null, [Also("object_handle")] string handle = "", [Also("output_path", "output")] string @out = "", bool overwrite = false)
    {
        var ids = Ids(job, handles, handle);
        using var copy = job.Empty();
        using var map = new IdMapping();
        return Tables.Attempt(() =>
        {
            job.Db.WblockCloneObjects(ids, SymbolUtilityServices.GetBlockModelSpaceId(copy), map, DuplicateRecordCloning.Ignore, false);
            if (@out.Length > 0) Save(job, copy, @out, "", overwrite, path => Dwg(copy, path));
        }, status => new { cloned = status == 0, errorstatus = status, input_count = ids.Count, dest_modelspace_entities = Count(copy), output_saved = status == 0 && @out.Length > 0 });
    }

    [Op("transform.database.deep_clone", "Copy objects inside the drawing, into its current space", Writes = true, Settles = true)]
    static object DeepClone(Job job, string[]? handles = null, [Also("object_handle")] string handle = "")
    {
        var ids = Ids(job, handles, handle).Cast<ObjectId>().ToArray();
        ObjectId[] made = [];
        return Tables.Attempt(() => made = Clones.Make(job, ids, job.Db.CurrentSpaceId), status =>
        {
            var clones = ids.Zip(status == 0 ? made : ids.Select(_ => ObjectId.Null), (id, clone) => new { source_handle = id, clone_handle = clone }).ToArray();
            return new { clones[0].source_handle, cloned = status == 0, clones[0].clone_handle, clones, staged_rolled_back = false, errorstatus = status };
        });
    }

    [Op("transform.database.insert_block", "Bring the model space of another drawing file in as a block definition", Writes = true)]
    static object InsertBlock(Job job, string name, string path)
    {
        using var source = Source(job, path);
        var id = ObjectId.Null;
        return Tables.Attempt(() =>
        {
            SymbolUtilityServices.ValidateSymbolName(name, false);
            if (job.Open<BlockTable>(job.Db.BlockTableId).Has(name)) throw new Exception(Autodesk.AutoCAD.Runtime.ErrorStatus.DuplicateRecordName, $"the drawing already has a block '{name}'");
            NewLayers.Bring(job.Db, () => ArchitecturalInsert.Bring(job, source, () => Drawing.Within(source, () => id = job.Db.Insert(name, source, preserveSourceDatabase: false))));
        }, status => new
        {
            block_name = name,
            created_block_record = status == 0,
            block_handle = id.IsNull ? null : id.Handle.ToString(),
            entity_count = id.IsNull ? 0 : job.Open<BlockTableRecord>(id).Cast<ObjectId>().Count(),
            staged_rolled_back = false,
            errorstatus = status
        });
    }

    [Op("acdb.database.create", "Create a default in-memory drawing and count its table records")]
    static object Create(Job job)
    {
        using var made = job.Empty();
        int Records(ObjectId table) { using var t = (SymbolTable)table.Open(OpenMode.ForRead); return t.Cast<ObjectId>().Count(); }
        return new { database_created = true, build_default_drawing = true, layer_count = Records(made.Db.LayerTableId), block_count = Records(made.Db.BlockTableId), linetype_count = Records(made.Db.LinetypeTableId), deleted_after_probe = true };
    }

    [Op("infra.hostapp.get_services", "Name of the running product, and whether it has a working drawing")]
    static object Services(Job job) => new { services_present = true, product = HostApplicationServices.Current.Product, working_db_present = HostApplicationServices.WorkingDatabase is not null, host_mode = job.Host };

    [Op("infra.hostapp.provide_services", "Name of the running product, and the size of its working drawing")]
    static object ProvideServices(Job job) => new { services_present = true, working_db_present = HostApplicationServices.WorkingDatabase is not null, product = HostApplicationServices.Current.Product, modelspace_count = job.ModelSpaceCount };

    [Op("infra.hostapp.set_working_db", "Make the drawing the working one, then put the previous one back")]
    static object SetWorking(Job job)
    {
        var previous = HostApplicationServices.WorkingDatabase;
        HostApplicationServices.WorkingDatabase = job.Db;
        var switched = HostApplicationServices.WorkingDatabase == job.Db;
        HostApplicationServices.WorkingDatabase = previous;
        return new { set_attempted = true, switched, restored = HostApplicationServices.WorkingDatabase == previous, host_mode = job.Host };
    }

    static object? Setting(Job job, string name)
    {
        if (job.Host != "side_database")
            try { return Application.GetSystemVariable(name); }
            catch (Exception) { return null; }
        return typeof(Database).GetProperty(name, BindingFlags.IgnoreCase | BindingFlags.Public | BindingFlags.Instance)?.GetValue(job.Db) switch
        {
            bool on => on ? 1 : 0,
            Enum choice => Convert.ToInt32(choice),
            IConvertible and not DateTime and var value => value,
            _ => throw new OpError(OpError.DocumentRequired, $"{name} is read from an open document")
        };
    }

    static void Needed(string path)
    {
        if (path.Length == 0) throw new OpError("MISSING_PATH", "path is required");
    }

    public static Scratch Source(Job job, string path) => job.CanBeTakenBack ? Unrecorded.Get(job.Db, () => Read(job, path)) : Read(job, path);

    static Scratch Read(Job job, string path)
    {
        Needed(path);
        try { return job.Beside(path); }
        catch (System.Exception e) { throw new OpError("READ_DWG_FAILED", $"{path}: {e.Message}"); }
    }

    static object Save(Job job, Database written, string output, string input, bool overwrite, Action<string> write)
    {
        if (output.Length == 0) throw new OpError("MISSING_OUTPUT_PATH", "out is required");
        if (!Path.IsPathFullyQualified(output)) throw new OpError("AUTHORIZED_OUTPUT_PATH_NOT_ABSOLUTE", $"{output} is not a full path");
        var full = Path.GetFullPath(output);
        if (new[] { input, job.Db.OriginalFileName, Copies.Contains(full) ? "" : Origin.Of(job.Db, job.Db.Filename) }.Any(o => o.Length > 0 && string.Equals(Path.GetFullPath(o), full, StringComparison.OrdinalIgnoreCase)))
            throw new OpError("ORIGINAL_WRITE_FORBIDDEN", $"{output} is the drawing itself");
        if (!overwrite && File.Exists(full)) throw new OpError("OUTPUT_EXISTS", $"{output} exists; pass overwrite to replace it");
        if (job.Host == "side_database" && !job.Alone) throw new OpError(OpError.DocumentRequired, "among other steps a copy is saved only from an open document");
        return Tables.Attempt(() => { Drawing.Write(written, () => write(full)); Copies.Add(full); }, status => new { written = status == 0, errorstatus = status, output_path = output, staged_db_only = true });
    }

    static void Dwg(Database db, string path)
    {
        if (File.Exists(path)) File.Move(path, Path.ChangeExtension(path, ".bak"), true);
        db.SaveAs(path, false, DwgVersion.Current, db.SecurityParameters);
    }

    static ObjectIdCollection Ids(Job job, string[]? handles, string handle)
    {
        var all = handles is { Length: > 0 } ? handles : [handle];
        return new([.. all.Select(h => Objects.Required(job, h))]);
    }

    static int Count(Database db)
    {
        using var space = (BlockTableRecord)SymbolUtilityServices.GetBlockModelSpaceId(db).Open(OpenMode.ForRead);
        return space.Cast<ObjectId>().Count();
    }
}
