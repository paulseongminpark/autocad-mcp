using System.Runtime.InteropServices;
using System.Text.Json;
using Autodesk.AutoCAD.ApplicationServices.Core;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;

[assembly: CommandClass(typeof(AutocadMcp.Engine.Commands))]
[assembly: ExtensionApplication(null)]

namespace AutocadMcp.Engine;

public static class Commands
{
    public const string ResultSchema = "autocad_mcp.native_job_result.v1";

    [CommandMethod("AUTOCAD_MCP_JOB", CommandFlags.Modal)]
    public static void Single()
    {
        var ok = Answer(Setting("AUTOCAD_MCP_JOB_IN"), Setting("AUTOCAD_MCP_JOB_OUT"), Setting("AUTOCAD_MCP_JOB_HOST_MODE"), HostApplicationServices.WorkingDatabase);
        Autodesk.AutoCAD.ApplicationServices.Core.Application.DocumentManager.MdiActiveDocument?.SetLispSymbol("AUTOCAD_MCP_JOB_OK", ok ? true : null);
    }

    static string Setting(string name) =>
        Application.DocumentManager.MdiActiveDocument?.GetLispSymbol(name) as string is { Length: > 0 } symbol ? symbol : Environment.GetEnvironmentVariable(name) ?? "";

    static bool Answer(string input, string output, string host, Database db)
    {
        var operation = "";
        object? result = null;
        (string Code, string Message)? fault = null;
        try
        {
            using var request = JsonDocument.Parse(File.ReadAllBytes(input));
            operation = request.RootElement.GetProperty("operation").GetString() ?? "";
            result = Execute(operation, request.RootElement, db, host.Length > 0 ? host : "coreconsole");
        }
        catch (OpError e) { fault = (e.Code, e.Message); result = e.Result; }
        catch (Autodesk.AutoCAD.Runtime.Exception e) { fault = (e.ErrorStatus.ToString(), e.Message); }
        catch (System.Exception e) { fault = (e.GetType().Name, e.Message); }
        using var file = File.Create(output);
        using var w = new Utf8JsonWriter(file, new JsonWriterOptions { Encoder = Wire.Options.Encoder, SkipValidation = true });
        w.WriteStartObject();
        w.WriteString("schema", ResultSchema);
        w.WriteString("engine", "autocad_dotnet");
        w.WriteString("operation", operation);
        if (result is not null) { w.WritePropertyName("result"); JsonSerializer.Serialize(w, result, result.GetType(), Wire.Options); }
        w.WriteString("status", fault is null ? "ok" : "error");
        if (fault is { } f) { w.WriteString("error_code", f.Code); w.WriteString("error", f.Message); }
        w.WriteEndObject();
        return fault is null;
    }

    static object? Execute(string operation, JsonElement request, Database db, string host)
    {
        var op = Op.Find(operation);
        using var tr = db.TransactionManager.StartTransaction();
        var result = op.Run(new Job(db, tr, host), request);
        tr.Commit();
        return result;
    }
}
