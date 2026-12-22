using System.Text.Json.Nodes;
using AutocadMcp.Ir;

namespace AutocadMcp.Host;

public sealed class JobAnswer(RouterArguments asked)
{
    const long Inline = 1 << 20;

    public string? Operation { get; set; } = asked.Operation is { Length: > 0 } id ? id : null;
    public string? Kind { get; set; }
    public string? Input { get; set; }
    public string? Before { get; set; }
    public string? After { get; set; }
    public bool Saved { get; set; }

    public Executed Refuse(string status, int code, string detail, params (string Name, JsonNode? Value)[] rest) =>
        Tell(status, code, false, [.. rest, ("detail", detail)]);

    public Executed Tell(string status, int code, bool executed, params (string Name, JsonNode? Value)[] rest)
    {
        var request = asked.InputPath is { Length: > 0 } path ? path : null;
        var told = new JsonObject
        {
            ["status"] = status,
            ["engine_exit_code"] = code,
            ["executed"] = executed,
            ["operation"] = Operation,
            ["write_mode"] = asked.WriteMode,
            ["input_kind"] = Kind,
            ["request_input"] = request,
            ["original_input"] = request,
            ["input"] = Input,
            ["working_sha256_before"] = Before,
            ["working_sha256_after"] = After,
            ["save_command_issued"] = Saved
        };
        foreach (var (name, value) in rest) told[name] = value;
        return new(code, told);
    }

    public static JsonNode? Short(string file) => new FileInfo(file) is { Exists: true, Length: <= Inline and > 0 } ? Json.Parse(File.ReadAllText(file)) : null;
}
