using Br = Autodesk.AutoCAD.BoundaryRepresentation;

namespace AutocadMcp.Engine.Ops;

static class Reading
{
    public static (T Value, int Status) Get<T>(Func<T> read, T fallback = default!)
    {
        try { return (read(), 0); }
        catch (Br.Exception e) { return (fallback, (int)e.ErrorStatus); }
        catch (Autodesk.AutoCAD.Runtime.Exception e) { return (fallback, (int)e.ErrorStatus); }
    }

    public static int Status(Action action) => Get(() => { action(); return true; }).Status;

    public static T Find<T>(this Job job, string handle, string missing = "ENTITY_NOT_FOUND") where T : Autodesk.AutoCAD.DatabaseServices.DBObject =>
        handle.Length > 0 ? job.Open<T>(handle, missing: missing) : throw new OpError("MISSING_ARG", "handle is required");
}
