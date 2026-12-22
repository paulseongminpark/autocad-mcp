using System.Text.Json.Nodes;

namespace AutocadMcp.Host;

public delegate void BuildIr(string graph, string drawing, string original, string saveTo);

public delegate JsonNode? CompareIr(string before, string after, string saveTo);

public delegate JsonObject CheckRun(Home home, string run, string after, string diff, string patch);

public sealed record PatchParts(BuildIr Build, CompareIr Compare, CheckRun Check)
{
    public static readonly PatchParts Real = new(
        (_, _, _, _) => throw new NotImplementedException("Ir/Builder"), (_, _, _) => throw new NotImplementedException("Ir/Diff"), (_, _, _, _, _) => throw new NotImplementedException("Ir/Check"));
}
