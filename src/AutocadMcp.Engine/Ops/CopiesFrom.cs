using System.ComponentModel;
using System.Security.Cryptography;
using Autodesk.AutoCAD.DatabaseServices;

namespace AutocadMcp.Engine.Ops;

static class CopiesFrom
{
    sealed record Group(string[] Handles, string BlockName = "");

    [Op("transform.database.copy_from", "Copy objects out of another drawing file exactly as they are there, with what no argument can describe: OLE data and the shape of regions, surfaces and solids", Writes = true)]
    static object CopyFrom(Job job, string path, [Description("[{handles, block_name}]: handles in the other drawing, and the block definition of this one to put the copies into; model space without block_name")] Group[] objects,
        [Description("SHA-256 the other file must have, so that the handles still mean the same objects")] string sha256 = "")
    {
        using var source = DatabaseFiles.Source(job, path);
        if (sha256.Length > 0 && !sha256.Equals(Hash(path), StringComparison.OrdinalIgnoreCase)) throw new OpError("SOURCE_CHANGED", $"{path} is not the file with SHA-256 {sha256}");
        var there = new Job(source, null!, job.Host);
        var clones = new List<object>();
        return Tables.Attempt(() => NewLayers.Bring(job.Db, () =>
        {
            foreach (var group in objects) clones.AddRange(Copy(job, there, path, group));
        }), status => new { copied = status == 0, errorstatus = status, path, clones });
    }

    static object[] Copy(Job job, Job there, string path, Group group)
    {
        var block = BlockDefinitions.Resolve(job, name: group.BlockName, write: true);
        ObjectId[] ids = [.. group.Handles.Select(h => Drawn(there, path, h))];
        using var wanted = new ObjectIdCollection(ids);
        using var map = new IdMapping();
        there.Db.WblockCloneObjects(wanted, block.ObjectId, map, DuplicateRecordCloning.Ignore, false);
        return [.. ids.Select(id => map.Contains(id) && map[id] is { IsCloned: true, Value: var clone } ? new { source_handle = id.Handle, clone_handle = clone.Handle }
            : throw new OpError("NOT_COPIED", $"AutoCAD did not copy {id.Handle}"))];
    }

    static ObjectId Drawn(Job there, string path, string handle)
    {
        var id = there.Id(handle);
        using var entity = id.Read<Entity>() ?? throw new OpError("WRONG_OBJECT_TYPE", $"{handle} is {id.ObjectClass.Name}, not something drawn");
        if (entity is Ole2Frame && Path.GetExtension(path).Equals(".dxf", StringComparison.OrdinalIgnoreCase)) throw new OpError("OLE_DATA_NOT_READ", $"the OLE data of {handle} is not read from a DXF file; give the DWG");
        if (entity is BlockReference) throw new OpError("WRONG_OBJECT_TYPE", $"{handle} is a block reference; bring its block with transform.database.insert_block");
        return id;
    }

    static string Hash(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return Convert.ToHexString(SHA256.HashData(file));
    }
}
