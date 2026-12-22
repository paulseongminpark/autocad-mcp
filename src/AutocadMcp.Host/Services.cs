using System.Text.Json.Nodes;

namespace AutocadMcp.Host;

public sealed record Step(string Operation, JsonNode? Args = null)
{
    public string? Answer { get; init; }
}

public sealed record Order(string? Drawing, IReadOnlyList<Step> Steps, string? SaveAs = null)
{
    public bool AsDocument { get; init; }
    public TimeSpan Limit { get; init; } = TimeSpan.FromMinutes(10);
}

public sealed record Answer(JsonObject Body, string Console, double Milliseconds)
{
    public int Process { get; init; }
    public bool Ok => (string?)Body["status"] == "ok";
}

public sealed class EngineFailure(string code, string message, string? log = null) : Exception(message)
{
    public string Code => code;
    public string? Log => log;
}

public interface IEngine
{
    Task<Answer> Run(Order order, CancellationToken stop);
}

public sealed class Services(Home home, IEngine engine)
{
    public Home Home => home;
    public IEngine Engine => engine;
}
