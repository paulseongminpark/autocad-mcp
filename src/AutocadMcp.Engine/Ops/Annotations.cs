using Autodesk.AutoCAD.DatabaseServices;

namespace AutocadMcp.Engine.Ops;

static class Annotations
{
    public static ObjectId Add(this Job job, Entity entity, string layer, string code = "APPEND_FAILED")
    {
        ObjectId id = default;
        Must(code, () => id = job.Append(entity, layer));
        return id;
    }

    public static Dictionary<string, object?> Created(this Job job, Entity entity, string layer, object? more = null)
    {
        var id = job.Add(entity, layer);
        Measure(entity);
        var report = new Dictionary<string, object?> { ["created"] = true, ["class"] = entity.GetRXClass().Name, ["handle"] = id, ["layer"] = layer, ["modelspace_entities_after"] = job.ModelSpaceCount };
        return more is null ? report : report.With(more);
    }

    public static void Measure(DBObject text)
    {
        if (text is not MText mtext) return;
        LastFont.BecomeOurs();
        _ = mtext.ActualWidth;
    }

    public static void Must(string code, Action step)
    {
        try { step(); }
        catch (Autodesk.AutoCAD.Runtime.Exception e) { throw new OpError(code, $"{code}: {e.ErrorStatus}"); }
    }

    public static bool Given(double size, string name) =>
        size >= 0 ? size > 0 : throw new OpError("INVALID_ARGUMENT", $"{name} must not be negative");
}
