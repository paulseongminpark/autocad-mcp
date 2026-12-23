using Autodesk.AutoCAD.DatabaseServices;

namespace AutocadMcp.Engine;

static class Making
{
    public static T Filled<T>(this T made, Action<T> fill) where T : DBObject
    {
        try { fill(made); }
        catch
        {
            made.Dispose();
            throw;
        }
        return made;
    }
}
