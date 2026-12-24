namespace AutocadMcp.Host;

public sealed class Autocad(Installation at, EngineFiles engine)
{
    readonly Lazy<Maker> maker = new(() => new(at.Console, at.FileVersion, EngineFiles.Name, engine.Sha256));

    public Installation At => at;
    public EngineFiles Engine => engine;
    public string Console => at.Console;
    public Maker Maker => maker.Value;

    public static Autocad Find(Engines engines) =>
        Find(engines, Home.Setting("AUTOCAD_MCP_AUTOCAD") is not { } given ? Installation.Known()
            : [[Installation.At(given) ?? throw new EngineFailure("AUTOCAD_NOT_FOUND", $"AUTOCAD_MCP_AUTOCAD is {given}, and there is no accoreconsole.exe there")]]);

    public static Autocad Find(Engines engines, IEnumerable<IEnumerable<Installation>> places)
    {
        Installation? without = null;
        foreach (var place in places)
        {
            var newest = place.OrderByDescending(i => i.Release).ToArray();
            foreach (var one in newest)
                if (engines.For(one.Release) is { } engine) return new(one, engine);
            without ??= newest.FirstOrDefault();
        }
        throw without is null
            ? new EngineFailure("AUTOCAD_NOT_FOUND", $"no AutoCAD was found; {engines.Offer}. Set AUTOCAD_MCP_AUTOCAD to the folder of one")
            : engines.Missing(without.Release, without.Folder);
    }
}
