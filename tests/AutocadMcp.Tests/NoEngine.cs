using AutocadMcp.Host;

namespace AutocadMcp.Tests;

sealed class NoEngine : IEngine
{
    public Task<Answer> Run(Order order, CancellationToken stop) => throw new InvalidOperationException("no engine in this test");
    public Task<Played> Play(Script script, CancellationToken stop) => throw new InvalidOperationException("no engine in this test");
}
