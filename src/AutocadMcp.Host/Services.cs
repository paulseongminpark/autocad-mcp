using System.Text.Json.Nodes;

namespace AutocadMcp.Host;

public sealed record Step(string Operation, JsonNode? Args = null)
{
    public string? Answer { get; init; }
}

public sealed record Order(string? Drawing, IReadOnlyList<Step> Steps, string? SaveAs = null)
{
    public bool AsDocument { get; init; }
    public bool CarryOn { get; init; }
    public string? Draft { get; } = SaveAs is null ? null : Path.Combine(Path.GetDirectoryName(Path.GetFullPath(SaveAs))!, $"~{Guid.NewGuid().ToString("N")[..8]}{Path.GetExtension(SaveAs)}");
    public TimeSpan Limit { get; init; } = TimeSpan.FromMinutes(10);
}

public sealed record Answer(JsonObject Body, string Console, double Milliseconds)
{
    public const string Lost = "associations_lost", Warnings = "warnings", Restarted = "the AutoCAD console ended while it worked on this, and a new one did it again";

    public int Process { get; init; }
    public Maker? By { get; init; }
    public bool Ok => (string?)Body["status"] == "ok";
    public bool NeedsDocument => Refused(Body) || Body["steps"] is JsonArray steps && steps.Any(Refused);

    public Answer Warn(string warning)
    {
        Pass(new() { [Warnings] = new JsonArray(warning) }, Body);
        return this;
    }

    public void Tell(JsonObject told)
    {
        if (Body["steps"] is JsonArray { Count: > 0 } steps && steps[0] is JsonObject step) Pass(step, told);
        Pass(Body, told);
    }

    public static void Pass(JsonObject from, JsonObject to)
    {
        foreach (var name in (string[])[Lost, Warnings])
            foreach (var one in from[name] as JsonArray ?? [])
            {
                var known = (JsonArray)(to[name] ??= new JsonArray());
                if (!known.Any(k => JsonNode.DeepEquals(k, one))) known.Add(one?.DeepClone());
            }
    }

    static bool Refused(JsonNode? said) => (string?)said?["error_code"] == "DOCUMENT_REQUIRED";
}

public sealed record Maker(string Autocad, string? AutocadVersion, string Engine, string EngineSha256);

public sealed record Script(string Drawing, IReadOnlyList<string> Lines)
{
    public bool Writes { get; init; }
    public Action? Opened { get; init; }
    public TimeSpan Limit { get; init; } = TimeSpan.FromMinutes(2);
}

public sealed record Played(int? ExitCode, string Output, double Milliseconds)
{
    public bool TimedOut => ExitCode is null;
}

public sealed class EngineFailure(string code, string message, string? log = null) : Exception(message)
{
    public string Code => code;
    public string? Log => log;
}

public interface IEngine
{
    Task<Answer> Run(Order order, CancellationToken stop);
    Task<Played> Play(Script script, CancellationToken stop);
}

public sealed class Services(Home home, IEngine engine)
{
    public Home Home => home;
    public IEngine Engine => engine;
}
