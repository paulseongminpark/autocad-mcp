using System.Runtime.InteropServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.GraphicsInterface;

namespace AutocadMcp.Engine;

static class LastFont
{
    static readonly Database home = new(true, true);
    static readonly TextStyle ours = new("simplex.shx", "", 1, 1, 0, 1, false, false, false, false, false, false, "");

    public static void BecomeOurs() => loadStyleRec(ours.UnmanagedObject, home.UnmanagedObject);

    [DllImport(Libraries.Acdb, EntryPoint = "?loadStyleRec@AcGiTextStyle@@UEBAHPEAVAcDbDatabase@@@Z")] static extern int loadStyleRec(nint style, nint database);
}
