namespace AutocadMcp.Host;

public sealed class Consoles(Home home) : IEngine
{
    public Home Home => home;

    public Task<Answer> Run(Order order, CancellationToken stop) => throw new NotImplementedException();
}
