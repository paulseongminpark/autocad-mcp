using Autodesk.AutoCAD.DatabaseServices;
using Exception = Autodesk.AutoCAD.Runtime.Exception;

namespace AutocadMcp.Engine.Ops;

static class Entities
{
    public static ObjectId Place(this Job job, Entity entity, string layer = "", Action? fill = null) => entity.Filled(_ =>
    {
        if (layer.Length > 0) entity.LayerId = job.Layer(layer);
        job.ModelSpace(true).AppendEntity(entity);
        fill?.Invoke();
        job.Tr.AddNewlyCreatedDBObject(entity, true);
    }).ObjectId;

    public static ObjectId[] Place(this Job job, DBObjectCollection pieces, string layer = "")
    {
        var left = new Queue<Entity>(pieces.Cast<Entity>());
        try
        {
            var placed = new ObjectId[left.Count];
            for (var i = 0; i < placed.Length; i++) placed[i] = job.Place(left.Dequeue(), layer);
            return placed;
        }
        finally { foreach (var piece in left) piece.Dispose(); }
    }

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

    public static T Edit<T>(this Job job, string handle, string missing = "ENTITY_NOT_FOUND", string? wrong = null) where T : Entity
    {
        if (Find(job, handle, missing) is not T found) throw new OpError(wrong ?? missing, $"{handle} is not a {typeof(T).Name}");
        job.Editable(found.ObjectId);
        found.UpgradeOpen();
        return found;
    }

    public static T Source<T>(this Job job, string handle) where T : Entity =>
        Find(job, handle, "ENTITY_NOT_FOUND") is var found && found is T entity ? entity
        : throw new OpError(found is Entity ? "INVALID_INPUT" : "ENTITY_NOT_FOUND", $"{handle} is not a {typeof(T).Name}");

    static DBObject Find(Job job, string handle, string missing) =>
        job.Open<DBObject>(handle.Length > 0 ? job.Id(handle, missing) : throw new OpError("MISSING_ARG", "a handle is required"));

    public static T Try<T>(string code, Func<T> work, Func<int, object>? report = null)
    {
        try { return work(); }
        catch (Exception e) { throw new OpError(code.Length > 0 ? code : e.ErrorStatus.ToString(), $"{e.ErrorStatus}: {e.Message}", report?.Invoke((int)e.ErrorStatus)); }
    }

    public static void Try(string code, Action work, Func<int, object>? report = null) => Try(code, () => { work(); return true; }, report);

    public static double Level(IEnumerable<double> heights, double? elevation = null)
    {
        double low = heights.Min(), high = heights.Max();
        if (high - low < 1e-6 && (elevation is not { } given || high == 0 && low == 0 || Math.Abs(given - low) < 1e-6)) return low == 0 ? elevation ?? 0 : low;
        throw new OpError("INVALID_ARGUMENT", "this entity lies at one elevation: every z must be the same and agree with elevation");
    }

    public static double Positive(double value, string name) => value > 0 ? value : throw new OpError("INVALID_ARGUMENT", $"{name} must be greater than 0");
}
