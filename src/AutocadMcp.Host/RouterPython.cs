using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AutocadMcp.Ir;
using Microsoft.Win32;

namespace AutocadMcp.Host;

public sealed class RouterPython(Home home, string asked)
{
    static readonly TimeSpan ProbeLimit = TimeSpan.FromMinutes(2), RunLimit = TimeSpan.FromMinutes(40);
    static readonly string[] Steering = ["PYTHONPATH", "PYTHONHOME", "PYTHONNOUSERSITE", "PYTHONUSERBASE"];

    readonly Lazy<string?> program = new(() => (asked.Length > 0 ? asked : Home.Setting("AUTOCAD_MCP_PYTHON")) is { } named ? Programs.Find(named) : Programs.Find("python") ?? Installed());
    Task<JsonObject>? tools;

    public string? Program => program.Value;
    string Script => Path.Combine(home.Root, "tools", "run_route.py");
    string Cache => Path.Combine(home.Local, "python_routes.json");

    public async Task<(bool Available, JsonArray Required)> Tools(string route, CancellationToken stop)
    {
        if (Program is null) return (false, new JsonArray(new JsonObject { ["name"] = "python", ["path"] = null, ["present"] = false, ["kind"] = "cli" }));
        var known = (await (tools ??= Look(stop)))["routes"]?[route];
        return ((bool?)known?["available"] ?? false, known?["required"]?.DeepClone().AsArray() ?? []);
    }

    public async Task<Executed> Run(string route, RouterArguments given, CancellationToken stop)
    {
        List<string> args = ["--route", route];
        foreach (var (flag, value) in ((string, string)[])[("--input", given.InputPath), ("--input2", given.InputPath2), ("--out", given.Out)])
            if (value.Length > 0) args.AddRange(flag, value);
        var ran = await Programs.Run(Program!, [Script, .. args], RunLimit, stop);
        return new(ran.ExitCode, Read(ran.Output) ?? (JsonNode)$"{ran.Output}\n{ran.Errors}".Trim());
    }

    async Task<JsonObject> Look(CancellationToken stop)
    {
        var python = Stamp();
        if (File.Exists(Cache) && Read(await File.ReadAllTextAsync(Cache, stop)) is JsonObject kept && (string?)kept["python"] == python && Unmoved(kept["folders"] as JsonObject)) return kept;
        var ran = await Programs.Run(Program!, [Script, "--probe"], ProbeLimit, stop);
        if (Read(ran.Output) is not JsonObject found || found["routes"] is not JsonObject) throw new RouterRefusal($"{Script} --probe gave no answer (exit {ran.ExitCode}): {ran.Errors.Trim()}");
        found["python"] = python;
        found["folders"] = new JsonObject(found["folders"]!.AsArray().Select(f => KeyValuePair.Create((string)f!, (JsonNode?)Time((string)f!))));
        Json.Save(found, Cache);
        return found;
    }

    string Stamp() => string.Join('|', [Program!, $"{Time(Program!)}", Script, $"{Time(Script)}", Digest.Of(Encoding.UTF8.GetBytes(string.Join('\n', Steering.Select(Home.Setting))))]);

    static bool Unmoved(JsonObject? folders) => folders is not null && folders.All(f => Time(f.Key) == (long)f.Value!);

    static long Time(string path) => File.GetLastWriteTimeUtc(path).Ticks;

    static JsonNode? Read(string text)
    {
        try { return Json.Parse(text); }
        catch (JsonException) { return null; }
    }

    static string? Installed()
    {
        foreach (var root in (RegistryKey[])[Microsoft.Win32.Registry.CurrentUser, Microsoft.Win32.Registry.LocalMachine])
        {
            using var core = root.OpenSubKey(@"Software\Python\PythonCore");
            foreach (var version in (core?.GetSubKeyNames() ?? []).OrderByDescending(v => Version.TryParse(v.Split('-')[0], out var n) ? n : new()))
            {
                using var key = core!.OpenSubKey($@"{version}\InstallPath");
                if (key?.GetValue("ExecutablePath") is string path && File.Exists(path)) return path;
            }
        }
        return null;
    }
}
