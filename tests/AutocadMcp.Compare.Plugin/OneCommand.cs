using Autodesk.AutoCAD.ApplicationServices.Core;
using Autodesk.AutoCAD.Runtime;

[assembly: CommandClass(typeof(AutocadMcp.Compare.OneCommand))]

namespace AutocadMcp.Compare;

public static class OneCommand
{
    [CommandMethod("COMPARE_STEPS", CommandFlags.Modal | CommandFlags.UsePickSet | CommandFlags.Redraw)]
    public static void Steps()
    {
        var document = Application.DocumentManager.MdiActiveDocument;
        var single = AppDomain.CurrentDomain.GetAssemblies().First(a => a.GetName().Name == "AutocadMcp.Engine").GetType("AutocadMcp.Engine.Session")!.GetMethod("Single")!;
        foreach (var line in File.ReadLines((string)document.GetLispSymbol("COMPARE_LIST"))) single.Invoke(null, [.. line.Split('|'), document.Database]);
    }
}
