using Autodesk.AutoCAD.GraphicsInterface;

namespace AutocadMcp.Engine;

static class LastFont
{
    static readonly TextStyle ours = new("simplex.shx", "", 1, 1, 0, 1, false, false, false, false, false, false, "AUTOCAD_MCP");

    public static void BecomeOurs() => _ = ours.LoadStyleRec;
}
