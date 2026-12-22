using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using AutocadMcp.Ir;

namespace AutocadMcp.Host;

public sealed record PatchFolder(string Root)
{
    public string Patch => In("patch.json");
    public string Journal => In("journal.json");
    public string Result => In("result.json");
    public string HandleMap => In("handle_map.json");
    public string Output => In("staged_output.dwg");
    public string Diff => In("cad_diff.json");
    public string Report => In("validation_report.json");
    public string Patterns => In("pats");

    public string Graph(string when) => Path.Combine(In(when), "database_graph.json");

    public string Ir(string when) => Path.Combine(In(when), "dwg_graph_ir.json");

    public string In(string name) => Path.Combine(Root, name);

    public string NewOutput() => In($"staged_output.{Guid.NewGuid().ToString("N")[..12]}.dwg");

    public FileStream? Hold()
    {
        Directory.CreateDirectory(Root);
        try { return new(In("run.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose); }
        catch (IOException) { return null; }
    }

    public (JsonObject? Finished, string? Refusal) Look(JsonNode? patch, string drawing, bool resume)
    {
        if (!File.Exists(Output)) return (null, null);
        if (string.Equals(drawing, Output, StringComparison.OrdinalIgnoreCase)) return (null, "the drawing to patch is the result this folder holds");
        if (!resume)
        {
            File.Move(Output, NewOutput());
            return (null, null);
        }
        if (Kept(Journal)?["applied"] is not JsonObject finished) return (null, "it holds a staged_output.dwg without the record of how it was made");
        if (Digest.Of(patch) != (string?)finished["patch_sha256"]) return (null, "it holds the result of a different patch");
        if (!File.Exists(drawing) || Hash(drawing) != (string?)finished["original_sha256"]) return (null, "it holds the result for a drawing with other content");
        if (Hash(Output) != (string?)finished["output_sha256"]) return (null, "its staged_output.dwg was changed after it was saved");
        return ((JsonObject)finished.DeepClone(), null);
    }

    public JsonNode? Kept(string file)
    {
        try { return File.Exists(file) ? Json.Parse(File.ReadAllText(file)) : null; }
        catch (JsonException) { return null; }
    }

    public static string Hash(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }
}
