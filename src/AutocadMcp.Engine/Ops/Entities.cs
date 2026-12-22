using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using Exception = Autodesk.AutoCAD.Runtime.Exception;

namespace AutocadMcp.Engine.Ops;

static class Entities
{
    public static ObjectId Place(this Job job, Entity entity, string layer = "", Action? fill = null)
    {
        if (layer.Length > 0) entity.LayerId = job.Layer(layer);
        var id = job.ModelSpace(true).AppendEntity(entity);
        fill?.Invoke();
        job.Tr.AddNewlyCreatedDBObject(entity, true);
        return id;
    }

    public static ObjectId[] Place(this Job job, DBObjectCollection pieces, string layer = "") => [.. pieces.Cast<Entity>().Select(p => job.Place(p, layer))];

    public static Dictionary<string, object?> CreateWithParts(this Job job, Entity entity, string layer, IEnumerable<Entity> parts, Action<Entity> append)
    {
        entity.SetDatabaseDefaults(job.Db);
        var id = job.Place(entity, layer, () =>
        {
            foreach (var part in parts)
            {
                part.LayerId = entity.LayerId;
                append(part);
                job.Tr.AddNewlyCreatedDBObject(part, true);
            }
        });
        return new() { ["created"] = true, ["errorstatus"] = 0, ["handle"] = id, ["layer"] = layer, ["modelspace_entities_after"] = job.ModelSpaceCount };
    }

    public static T Edit<T>(this Job job, string handle, string missing = "ENTITY_NOT_FOUND", string wrong = "INVALID_INPUT") where T : Entity
    {
        try
        {
            return job.Tr.GetObject(job.Id(handle, missing), OpenMode.ForWrite, false, false) as T ?? throw new OpError(wrong, $"{handle} is not a {typeof(T).Name}");
        }
        catch (Exception e) when (e.ErrorStatus == ErrorStatus.OnLockedLayer)
        {
            throw new OpError(missing, $"{handle} is on a locked layer");
        }
    }

    public static T Source<T>(this Job job, string handle) where T : Entity =>
        job.Tr.GetObject(job.Id(handle), OpenMode.ForRead, false) as T ?? throw new OpError("INVALID_INPUT", $"{handle} is not a {typeof(T).Name}");

    public static T Try<T>(string code, Func<T> work, Func<int, object>? report = null)
    {
        try { return work(); }
        catch (Exception e) { throw new OpError(code.Length > 0 ? code : e.ErrorStatus.ToString(), $"{e.ErrorStatus}: {e.Message}", report?.Invoke((int)e.ErrorStatus)); }
    }

    public static void Try(string code, Action work, Func<int, object>? report = null) => Try(code, () => { work(); return true; }, report);

    public static double Positive(double value, string name) => value > 0 ? value : throw new OpError("INVALID_ARGUMENT", $"{name} must be greater than 0");
}
