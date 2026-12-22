using System.Text.Json.Nodes;
using AutocadMcp.Ir;

namespace AutocadMcp.Host;

public delegate void BuildIr(string graph, Origin origin, string saveTo);

public delegate JsonNode? CompareIr(string before, string after, string saveTo);

public delegate JsonObject CheckRun(Home home, string run, string after, string diff, string patch);

public sealed record PatchParts(BuildIr Build, CompareIr Compare, CheckRun Check)
{
    public static readonly PatchParts Real = new(
        (graph, origin, saveTo) => Reading.Build(new GraphAnswer(File.ReadAllBytes(graph)), origin, saveTo),
        (_, _, _) => throw new NotImplementedException("Ir/Diff"),
        (home, run, after, diff, patch) => Ir.Check.Report(new CheckInput(home.Registry, home.DiffSchema) { RunDir = run, Ir = after, Diff = diff, Patch = patch }));
}
