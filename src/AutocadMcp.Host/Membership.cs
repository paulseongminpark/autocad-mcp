using System.Text.Json.Nodes;
using AutocadMcp.Ir;

namespace AutocadMcp.Host;

public static class Membership
{
    const string Outside = "output directory is outside permitted staging/, runs/, D:\\90_tmp, D:\\20_runs, or %TEMP% roots";

    public static readonly Tool[] Tools =
    [
        new("cad.inspect_display_membership", "Which straight segments of the target layers model space shows, through blocks, layer states and clips. PASS writes display_membership_receipt.json, target_population_oracle.json (counts and stable segment ids per layer) and native_cad_job_result.json (every shown segment with its coordinates).",
        [
            new("dwg", Kind.Text, "Path of the drawing. It is only read.", true, Also: ["dwg_path"]),
            new("target_layers", Kind.Texts, "Names of the layers to resolve.", true, Extra: """{"items":{"type":"string","minLength":1},"minItems":1,"uniqueItems":true}"""),
            new("geometry_scope", Kind.Text, "strict_layer_entities_v1 refuses a target layer that holds anything but straight lines. linear_segments_v1 takes the straight segments and counts the rest as excluded.", OneOf: [MembershipRun.Strict, MembershipRun.Linear], Default: MembershipRun.Strict),
            new("out", Kind.Text, "New or empty folder for the result files, inside staging or runs of autocad-mcp, D:\\90_tmp, D:\\20_runs or %TEMP%.", Also: ["out_dir"]),
            new("timeout", Kind.Whole, "Seconds to wait.", Default: "240", Extra: """{"minimum":1}""")
        ], Inspect)
    ];

    static async Task<JsonObject> Inspect(Call call)
    {
        var limit = call.Whole("timeout");
        if (limit < 1) throw new BadCall("timeout must be at least 1");
        var home = call.Services.Home;
        var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(call.Has("out") ? call.Text("out") : home.NewRun("display_membership")));
        var run = new MembershipRun(call.Services.Engine, folder, call.Text("dwg"), call.Texts("target_layers")!, call.Text("geometry_scope"), TimeSpan.FromSeconds(limit));

        if (!Allowed(folder, home))
        {
            var refused = run.Told("BLOCKED", $"unsafe display-membership output directory: {Outside}");
            refused["output_validation"] = new JsonObject { ["valid"] = false, ["path"] = folder, ["reason"] = Outside };
            return refused;
        }
        try { Directory.CreateDirectory(folder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return run.Told("BLOCKED", $"cannot create display-membership output directory: {e.Message}"); }
        var children = Directory.GetFileSystemEntries(folder).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        if (children.Length > 0)
        {
            var refused = run.Told("BLOCKED", $"display-membership output directory is not fresh; pre-existing children: {string.Join(", ", children)}");
            refused["evidence_preserved"] = true;
            return refused;
        }

        var report = await run.Observe(call.Stop);
        Json.Save(report, run.Receipt);
        report["receipt"] = run.Receipt;
        return report;
    }

    static bool Allowed(string folder, Home home) =>
        ((string[])[Path.Combine(home.Root, "staging"), home.Runs, @"D:\90_tmp", @"D:\20_runs", Path.GetTempPath()])
            .Any(root => folder.StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
}
