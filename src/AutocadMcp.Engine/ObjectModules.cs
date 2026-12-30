using Autodesk.AutoCAD.Runtime;

namespace AutocadMcp.Engine;

static class ObjectModules
{
    static readonly string[] Applications = ["ISM", "AcMPolygonObj15", "SceneOE", "AcDbSmartCenter"];

    public static void Load()
    {
        foreach (var application in Applications)
            try { SystemObjects.DynamicLinker.LoadApp(application, false, false); }
            catch (System.Exception e) when (e is Autodesk.AutoCAD.Runtime.Exception or InvalidOperationException) { Warnings.Add($"AutoCAD did not load {application}; objects of this DXF that need it are not read: {e.Message}"); }
    }
}
