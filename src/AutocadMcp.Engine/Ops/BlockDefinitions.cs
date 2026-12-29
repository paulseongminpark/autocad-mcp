using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using Exception = Autodesk.AutoCAD.Runtime.Exception;

namespace AutocadMcp.Engine.Ops;

static class BlockDefinitions
{
    [Op("write.block.simple_create", "Create an empty block definition, by default seeded with one line", Writes = true)]
    static object Create(Job job, string name, bool seedLine = true, Point3d origin = default)
    {
        var table = job.Open<BlockTable>(job.Db.BlockTableId, true);
        var created = !table.Has(Tables.Given(name));
        return Tables.Attempt(() =>
        {
            if (!created) return;
            var block = new BlockTableRecord { Name = name, Origin = origin };
            table.Add(block);
            if (seedLine) job.Append(new Line(Point3d.Origin, new Point3d(5, 0, 0)), space: block);
            job.Tr.AddNewlyCreatedDBObject(block, true);
        }, status => new { created = created && status == 0, errorstatus = status, name, block_definitions_after = Definitions(job).Count() });
    }

    [Op("write.block.insert", "Insert a block reference into model space", Writes = true)]
    static object Insert(Job job, string name, Point3d position = default)
    {
        var handle = "";
        return Tables.Attempt(() =>
        {
            var id = Tables.Find(job, job.Db.BlockTableId, Tables.Given(name));
            if (id.IsNull) throw new Exception(ErrorStatus.KeyNotFound, $"no block definition named '{name}'");
            handle = job.Append(new BlockReference(position, id)).Handle.ToString();
        }, status => new { inserted = status == 0, errorstatus = status, name, position, handle, modelspace_entities_after = job.ModelSpaceCount });
    }

    [Op("inspect.block.count", "Names of the user block definitions, and whether the given name is one of them")]
    static object Count(Job job, string name = "")
    {
        var names = Definitions(job).Select(b => b.Name).ToArray();
        return new { block_definitions = names.Length, target_found = names.Contains(name), target = name, names };
    }

    [Op("inspect.blocks", "User block definitions with their entity counts")]
    static object List(Job job)
    {
        var records = Definitions(job).Select(b => new { name = b.Name, entity_count = b.Cast<ObjectId>().Count() }).ToArray();
        return new { block_definitions = records.Length, records };
    }

    [Op("inspect.xref.list", "Names of the external references")]
    static object Xrefs(Job job)
    {
        var names = Records(job).Where(b => b.IsFromExternalReference).Select(b => b.Name).ToArray();
        return new { xrefs = names.Length, names };
    }

    [Op("inspect.symboltable.block", "Every block table record with its handle, and an optional lookup by name")]
    static object Table(Job job, string name = "")
    {
        var records = Records(job).Select(b => new { handle = b.Handle, name = b.Name }).ToArray();
        return new { count = records.Length, records, lookup = Tables.Lookup(job, job.Db.BlockTableId, name) };
    }

    [Op("inspect.block.iterate", "Entities of a block definition, or of model space")]
    static object Iterate(Job job, string blockHandle = "", string blockName = "", bool includeXdata = false)
    {
        var block = Resolve(job, blockHandle, blockName);
        var entities = new List<object>();
        foreach (ObjectId id in block)
        {
            using var entity = (Entity)id.Open(OpenMode.ForRead);
            var row = Values.Common(entity);
            row["dxf_name"] = id.ObjectClass.DxfName;
            if (includeXdata) row["xdata"] = Xdata.Blocks(entity);
            entities.Add(row);
        }
        return new { block_handle = block.Handle, block_name = block.Name, entity_count = entities.Count, entities };
    }

    [Op("inspect.entity.count", "Number of model space entities, and of those with the given DXF name")]
    static object CountEntities(Job job, string type = "")
    {
        var ids = job.ModelSpace().Cast<ObjectId>().ToArray();
        return new { modelspace_entities = ids.Length, type, matching_entities = ids.Count(id => Matches(id, type)) };
    }

    [Op("inspect.entities", "Model space entities, optionally only those of one type, such as LINE or AcDbLine")]
    static object ListEntities(Job job, string type = "", int limit = 1000)
    {
        var ids = job.ModelSpace().Cast<ObjectId>().ToArray();
        var matching = ids.Where(id => Matches(id, type)).ToArray();
        var entities = matching.Take(limit > 0 ? limit : 1000).Select(id =>
        {
            using var entity = (Entity)id.Open(OpenMode.ForRead);
            return new { handle = id.Handle, dxf_name = id.ObjectClass.DxfName, @class = id.ObjectClass.Name, layer = entity.Layer };
        }).ToArray();
        return new { modelspace_entities = ids.Length, type, matching_entities = matching.Length, returned = entities.Length, truncated = matching.Length > entities.Length, entities };
    }

    public static BlockTableRecord Resolve(Job job, string handle = "", string name = "", bool write = false)
    {
        if (handle.Length > 0) return job.Open<BlockTableRecord>(handle, write, "BLOCK_NOT_FOUND");
        if (name.Length == 0) return job.ModelSpace(write);
        var id = Tables.Find(job, job.Db.BlockTableId, name);
        if (id.IsNull) throw new OpError("BLOCK_NOT_FOUND", $"no block definition named '{name}'");
        return job.Open<BlockTableRecord>(id, write);
    }

    static bool Matches(ObjectId id, string type) => type.Length == 0 || type.Equals(id.ObjectClass.DxfName, StringComparison.OrdinalIgnoreCase) || type.Equals(id.ObjectClass.Name, StringComparison.OrdinalIgnoreCase);

    static IEnumerable<BlockTableRecord> Records(Job job) => job.Open<BlockTable>(job.Db.BlockTableId).Cast<ObjectId>().Select(id => job.Open<BlockTableRecord>(id));

    static IEnumerable<BlockTableRecord> Definitions(Job job) => Records(job).Where(b => !b.IsLayout && !b.IsAnonymous && !b.IsFromExternalReference);
}
