using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace AutocadMcp.Host;

public sealed class WindowScript(Home home, RouterArguments asked, Func<IWindow?> attach)
{
    static readonly TimeSpan Taken = TimeSpan.FromSeconds(10);

    public async Task<Executed> Run(CancellationToken stop)
    {
        if (!File.Exists(asked.Script)) return Told(-10, "SCRIPT_REQUIRED", "live_edit/full_autocad mode requires -Script <file.scr>.");
        if (asked.WriteMode != "live_edit") return Told(-17, "WRITE_MODE_UNSUPPORTED", "A script changes the open drawing. Use -WriteMode live_edit for that, or -HostMode coreconsole to run it on a file.");
        string? active = null;
        var window = attach();
        try
        {
            if (window is null) return Told(-11, "NO_ACTIVE_AUTOCAD", "No running AutoCAD COM application was found for live_edit/full_autocad mode.");
            if (!await window.Settle(stop)) return Told(-15, "FULL_AUTOCAD_BUSY_BEFORE_SEND", Quiet.Busy);
            active = window.Drawing;
            if (active is null) return Told(-12, "NO_ACTIVE_DOCUMENT", "AutoCAD is running but has no active document.");
            if (WindowJob.Other(asked, active) is { } wanted)
                return Told(-13, "ACTIVE_DOCUMENT_MISMATCH", "Refusing to send live edit commands to a different active drawing.", ("requested_input", wanted), ("active_document", active));
            var script = Path.Combine(RouterJob.Folder(home, asked, "dwg_truth_autocad_live_edit"), "live_autocad_script_sent.scr");
            File.WriteAllBytes(script, File.ReadAllBytes(asked.Script));
            var sending = Task.Run(() => window.Send(string.Join('\n', [.. RouterScript.Lines(script), ""])), stop);
            if (await Task.WhenAny(sending, Task.Delay(Taken, stop)) == sending) await sending;
            return Told(0, "command_sent_async", "Commands were sent to the active document through COM SendCommand. AutoCAD runs them by itself; the script should include any required SAVE/QSAVE command.",
                ("host", "full_autocad_com_active_document"), ("write_mode", "live_edit"), ("active_document", active), ("script", script));
        }
        catch (COMException e) { return Told(-14, "SENDCOMMAND_FAILED", e.Message, ("active_document", active)); }
        finally { window?.Dispose(); }
    }

    static Executed Told(int code, string status, string detail, params (string, JsonNode?)[] rest) =>
        new(code, new JsonObject([KeyValuePair.Create("status", (JsonNode?)status), .. rest.Select(r => KeyValuePair.Create(r.Item1, r.Item2)), KeyValuePair.Create("detail", (JsonNode?)detail)]));
}
