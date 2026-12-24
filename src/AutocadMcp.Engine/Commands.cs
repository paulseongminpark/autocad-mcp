using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using Application = Autodesk.AutoCAD.ApplicationServices.Core.Application;

[assembly: CommandClass(typeof(AutocadMcp.Engine.Commands))]
[assembly: ExtensionApplication(null)]

namespace AutocadMcp.Engine;

public static class Commands
{
    const string Job = "AUTOCAD_MCP_JOB", Pipe = "AUTOCAD_MCP_SERVE", Nothing = "AUTOCAD_MCP_NOTHING", Done = "AUTOCAD_MCP_JOB_OK";
    const CommandFlags KeepingTheSelection = CommandFlags.Modal | CommandFlags.UsePickSet | CommandFlags.Redraw;

    [CommandMethod(Job, KeepingTheSelection)]
    public static void Single() => Run(Job, document =>
    {
        document.SetLispSymbol(Done, null);
        if (Session.Single(Setting("AUTOCAD_MCP_JOB_IN"), Setting("AUTOCAD_MCP_JOB_OUT"), HostApplicationServices.WorkingDatabase)) document.SetLispSymbol(Done, true);
    });

    [CommandMethod(Pipe, CommandFlags.Modal)]
    public static void Serve() => Run(Pipe, _ => Session.Serve(Setting("AUTOCAD_MCP_PIPE"), TimeSpan.FromSeconds(int.TryParse(Setting("AUTOCAD_MCP_IDLE"), out var idle) ? idle : 300)));

    [CommandMethod(Nothing, KeepingTheSelection)]
    public static void End() { }

    public static void Run(string command, Action<Document> work)
    {
        var document = Application.DocumentManager.MdiActiveDocument;
        try { work(document); }
        catch (System.Exception e) { document.Editor.WriteMessage($"\n{command}: {e.Message}\n"); }
    }

    public static void EndOne() => Application.DocumentManager.MdiActiveDocument.Editor.Command(Nothing);

    internal static void Finish(Followers? followers)
    {
        followers?.LeaveToUs();
        Drawing.Apart(EndOne);
    }

    static string Setting(string name) =>
        Application.DocumentManager.MdiActiveDocument?.GetLispSymbol(name) as string is { Length: > 0 } symbol ? symbol : Environment.GetEnvironmentVariable(name) ?? "";
}
