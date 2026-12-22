using System.Reflection;
using System.Text.Json.Nodes;
using AutocadMcp.Ir;

namespace AutocadMcp.Host;

public static class Status
{
    const string EngineFile = "AutocadMcp.Engine.dll";

    public static readonly Tool[] Tools =
    [
        new("cad.status", "Versions, available operations and the state of this installation. Does not start AutoCAD.",
        [
            new("schema_version", Kind.Whole, "1 is the flat shape, 2 separates revision, capability and proof.", OneOf: ["1", "2"], Default: "1"),
            new("expected_revision", Kind.Text, "Commit the caller expects this checkout to be at. Needs schema_version 2.", Extra: """{"pattern":"^[0-9a-f]{40}$"}""")
        ], Read, """{"allOf":[{"if":{"required":["expected_revision"]},"then":{"properties":{"schema_version":{"const":2}},"required":["schema_version"]}}]}""")
    ];

    static async Task<JsonObject> Read(Call call)
    {
        var version = call.Whole("schema_version");
        var expected = call.Has("expected_revision") ? call.Text("expected_revision") : null;
        if (version is not (1 or 2)) throw new BadCall("schema_version must be exactly 1 or 2");
        if (version == 1 && expected is not null) throw new BadCall("expected_revision is valid only when schema_version is 2");
        var home = call.Services.Home;
        var report = new JsonObject
        {
            ["schema"] = Names.Of($"cadctl.status.v{version}"),
            ["status"] = "ok",
            ["version"] = Server.Version,
            ["build_commit"] = Built(),
            ["router_home"] = home.Root
        };
        return version == 1 ? Flat(report, home) : Projected(report, home, Anchor(Checkout.Revision(home.Root), expected, await Checkout.Changed(home.Root, call.Stop)));
    }

    static JsonObject Flat(JsonObject report, Home home)
    {
        var (autocad, engine) = Installed(home);
        var coverage = Registry.Coverage(home);
        report["commit"] = Checkout.Revision(home.Root);
        report["registry"] = new JsonObject
        {
            ["operation_count"] = (int)coverage["operation_count"]!,
            ["implemented"] = (int)coverage["wired_count"]!,
            ["blocked"] = (int?)coverage["computed_by_status"]!["blocked"] ?? 0,
            ["unknown"] = (int)coverage["unknown_count"]!,
            ["consistent"] = (bool)coverage["consistent"]!
        };
        report["native_available"] = (bool)autocad["found"]! && (bool)engine["present"]!;
        report["autocad"] = autocad;
        report["engine"] = engine;
        string?[] missing =
        [
            (string?)autocad["reason"],
            (bool)engine["present"]! ? null : $"no {EngineFile} under {Path.Combine(home.Root, "prebuilt")}",
            (bool)coverage["consistent"]! ? null : "the operation registry is inconsistent"
        ];
        if (missing.OfType<string>().ToArray() is { Length: > 0 } reasons)
        {
            report["status"] = "partial";
            report["reason"] = string.Join("; ", reasons);
        }
        return report;
    }

    static JsonObject Projected(JsonObject report, Home home, JsonObject anchor)
    {
        var (autocad, engine) = Installed(home);
        var coverage = Registry.Coverage(home);
        string[] listed = [.. AutocadMcp.Host.Tools.All.Where(t => t.Listed).Select(t => t.Name).Order(StringComparer.Ordinal)];
        report["status"] = "PASS";
        report["status_scope"] = "projection_assembly_only";
        report["anchor"] = anchor;
        report["capability"] = new JsonObject
        {
            ["operation_registry"] = coverage,
            ["mcp_surface"] = new JsonObject { ["tool_count"] = listed.Length, ["tool_names"] = new JsonArray([.. listed.Select(n => JsonValue.Create(n))]) }
        };
        report["proof"] = new JsonObject { ["engine"] = engine };
        report["autocad"] = autocad;
        report["runtime_observation"] = new JsonObject
        {
            ["status"] = "BLOCKED",
            ["observation"] = "NOT_RUN",
            ["reason_code"] = "LIVE_OBSERVATION_NOT_RUN",
            ["reason"] = "cad.status does not start AutoCAD"
        };
        return report;
    }

    static JsonObject Anchor(string? observed, string? expected, bool? changed)
    {
        var (code, message) =
            expected is null ? ("EXPECTED_REVISION_NOT_BOUND", "no independent expected revision was supplied; the observed HEAD is not accepted as its own anchor")
            : observed is null ? ("REVISION_NOT_OBSERVED", "no commit could be read from .git at the installation root")
            : observed != expected ? ("HEAD_MISMATCH", "checkout HEAD does not match expected_revision")
            : (null, null);
        return new JsonObject
        {
            ["status"] = code is null ? "PASS" : "BLOCKED",
            ["verification"] = code switch { null => "VERIFIED", "HEAD_MISMATCH" => "BLOCKED", _ => "UNKNOWN" },
            ["reason_code"] = code,
            ["expected_revision"] = expected,
            ["observed_revision"] = observed,
            ["uncommitted_changes"] = changed is { } known ? known : "UNKNOWN",
            ["errors"] = code is null ? new JsonArray() : new JsonArray(new JsonObject { ["code"] = code, ["message"] = message })
        };
    }

    static (JsonObject Autocad, JsonObject Engine) Installed(Home home)
    {
        var prebuilt = Path.Combine(home.Root, "prebuilt");
        var carrying = Directory.Exists(prebuilt)
            ? Directory.GetDirectories(prebuilt).Where(year => File.Exists(Path.Combine(year, EngineFile))).Order(StringComparer.Ordinal).LastOrDefault()
            : null;
        JsonObject autocad;
        Autocad? found = null;
        try
        {
            found = home.Autocad;
            autocad = new JsonObject { ["found"] = true, ["console"] = found.Console };
        }
        catch (EngineFailure e) { autocad = new JsonObject { ["found"] = false, ["reason"] = e.Message }; }
        var version = carrying is null ? null : (found ?? new Autocad("", carrying)).Version;
        return (autocad, new JsonObject { ["present"] = carrying is not null, ["version"] = version });
    }

    static string? Built() =>
        typeof(Status).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+') is [_, var commit] ? commit : null;
}
