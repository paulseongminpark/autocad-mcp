using Autodesk.AutoCAD.ApplicationServices.Core;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;

[assembly: CommandClass(typeof(AutocadMcp.Engine.Commands))]
[assembly: ExtensionApplication(null)]

namespace AutocadMcp.Engine;

public static class Commands
{
    public const string Nothing = "AUTOCAD_MCP_NOTHING";

    [CommandMethod("AUTOCAD_MCP_JOB", CommandFlags.Modal | CommandFlags.UsePickSet | CommandFlags.Redraw)]
    public static void Single()
    {
        var ok = Session.Single(Setting("AUTOCAD_MCP_JOB_IN"), Setting("AUTOCAD_MCP_JOB_OUT"), HostApplicationServices.WorkingDatabase);
        Application.DocumentManager.MdiActiveDocument?.SetLispSymbol("AUTOCAD_MCP_JOB_OK", ok ? true : null);
    }

    [CommandMethod("AUTOCAD_MCP_SERVE", CommandFlags.Modal)]
    public static void Serve() => Session.Serve(Setting("AUTOCAD_MCP_PIPE"), TimeSpan.FromSeconds(int.TryParse(Setting("AUTOCAD_MCP_IDLE"), out var idle) ? idle : 300));

    [CommandMethod(Nothing, CommandFlags.Modal)]
    public static void End() { }

    static string Setting(string name) =>
        Application.DocumentManager.MdiActiveDocument?.GetLispSymbol(name) as string is { Length: > 0 } symbol ? symbol : Environment.GetEnvironmentVariable(name) ?? "";
}
