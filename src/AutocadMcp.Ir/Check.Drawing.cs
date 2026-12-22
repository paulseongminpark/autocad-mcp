using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AutocadMcp.Ir;

public static partial class Check
{
    const string NoIr = "no IR document supplied";

    static readonly Dictionary<string, (bool SymbolTable, string Key)> Sections = new()
    {
        ["layers"] = (true, "layers"), ["linetypes"] = (true, "linetypes"), ["text_styles"] = (true, "text_styles"), ["dim_styles"] = (true, "dim_styles"),
        ["block_table_records"] = (true, "block_table_records"), ["ucs"] = (true, "ucs"), ["views"] = (true, "views"), ["viewports"] = (true, "viewports"),
        ["registered_apps"] = (true, "app_ids"), ["app_ids"] = (true, "app_ids"), ["entities"] = (false, "entities"),
        ["block_definitions"] = (false, "block_definitions"), ["block_references"] = (false, "block_references"), ["layouts"] = (false, "layouts"),
        ["dictionaries"] = (false, "dictionaries"), ["xrecords"] = (false, "xrecords"), ["xrefs"] = (false, "xrefs")
    };

    static JsonObject SchemaPresent(Document ir)
    {
        const string id = "ir_schema_present", about = "the IR document carries the expected schema tag";
        var wanted = Names.Of("dwg_graph_ir.v1");
        if (ir.Root is not { } root) return Gate(id, "blocked", about, ir.Error ?? NoIr, wanted, compare: "eq");
        var tag = At(root, "schema");
        var ok = Names.Is(Str(tag), "dwg_graph_ir.v1");
        return Gate(id, ok ? "pass" : "fail", about, ok ? "" : $"IR.schema does not equal {wanted}", wanted, Copy(tag), "eq", evidence: ir.Path);
    }

    static JsonObject CountConsistency(Document ir)
    {
        const string id = "entity_count_consistency", about = "diagnostics.entity_count == len(entities) == independent summary count (when present)";
        if (ir.Root is not { } root) return Gate(id, "blocked", about, ir.Error ?? NoIr, compare: "eq");
        var entities = At(root, "entities");
        var diagnostics = At(root, "diagnostics");
        if (entities.ValueKind is not JsonValueKind.Array || Int(At(diagnostics, "entity_count")) is not { } claimed)
            return Gate(id, "fail", about, "IR is missing entities[] or an integer diagnostics.entity_count", compare: "eq", evidence: ir.Path);
        var realized = entities.GetArrayLength();
        var (summary, from) = Summary(root, diagnostics);
        var problems = new List<string>();
        if (claimed != realized) problems.Add($"asserted entity_count={claimed} but len(entities)={realized}");
        if (summary is not null && summary != claimed) problems.Add($"independent {from}={summary} != asserted {claimed}");
        var detail = problems.Count > 0 ? string.Join("; ", problems)
            : $"entity_count==len(entities)=={claimed}" + (summary is null ? "" : $" (cross-checked vs {from}={summary})");
        return Gate(id, problems.Count > 0 ? "fail" : "pass", about, detail, claimed, realized, "eq", evidence: ir.Path);
    }

    static (long?, string) Summary(JsonElement root, JsonElement diagnostics)
    {
        if (Int(At(diagnostics, "realized_entity_count")) is { } realized) return (realized, "diagnostics.realized_entity_count");
        var byType = At(diagnostics, "entities_by_type");
        if (byType.ValueKind is JsonValueKind.Object && byType.EnumerateObject().ToList() is { Count: > 0 } counts && counts.All(c => Int(c.Value) is not null))
            return (counts.Sum(c => Int(c.Value)!.Value), "diagnostics.entities_by_type(sum)");
        return (Int(At(At(root, "source"), "summary_modelspace_count")), "source.summary_modelspace_count");
    }

    static JsonObject NoOriginalWrite(Document ir)
    {
        const string id = "no_original_write_evidence", about = "the original drawing was not written: it was read from a copy, or read in place and is still the same bytes";
        if (ir.Root is not { } root) return Gate(id, "blocked", about, ir.Error ?? NoIr);
        var source = At(root, "source");
        var read = Str(At(source, "dwg_path"));
        var original = Str(At(source, "original_path"));
        if (string.IsNullOrEmpty(read)) return Gate(id, "fail", about, "cannot tell which file was read (no source.dwg_path)");
        var paths = new JsonObject { ["dwg_path"] = read, ["original_path"] = original };
        if (original is not null && !SamePath(read, original)) return Gate(id, "pass", about, "read from a copy, not the original", actual: paths, compare: "ne");
        if (original is null)
            return read.Split('\\', '/').Contains("staging", StringComparer.OrdinalIgnoreCase)
                ? Gate(id, "pass", about, "read from a copy under staging/", actual: paths, compare: "ne")
                : Gate(id, "partial", about, "weak evidence: no original_path and the file is not under staging/", actual: paths, required: false);

        var recorded = Str(At(source, "sha256"));
        if (recorded is null || !File.Exists(original))
            return Gate(id, "skipped", about, recorded is null
                ? "read in place, but the IR records no sha256 to compare the original with"
                : "read in place, but the original is no longer at original_path", actual: paths, required: false);
        string now;
        try
        {
            using var stream = new FileStream(original, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            now = Convert.ToHexStringLower(SHA256.HashData(stream));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Gate(id, "blocked", about, $"read in place, but the original could not be read to compare: {e.Message}", recorded, compare: "eq");
        }
        return now.Equals(recorded, StringComparison.OrdinalIgnoreCase)
            ? Gate(id, "pass", about, "read in place and the original is byte-identical to what was read", recorded, now, "eq")
            : Gate(id, "partial", about, "read in place and the original has changed since: the IR no longer describes it", recorded, now, "eq", false);
    }

    static JsonObject NoFakeSuccess(Document ir)
    {
        const string id = "no_fake_success", about = "coverage flags claim no section the IR never emitted and no entity count that entities[] cannot back";
        if (ir.Root is not { } root) return Skip(id, about, "no IR supplied; no-fake-success gate skipped");
        var coverage = At(At(root, "diagnostics"), "coverage");
        var found = new JsonArray();
        var said = new List<string>();
        void Offender(string section, string reason)
        {
            found.Add((JsonNode)new JsonObject { ["section"] = section, ["reason"] = reason });
            said.Add($"{section} ({reason})");
        }
        var statuses = At(coverage, "section_status");
        if (statuses.ValueKind is JsonValueKind.Object)
            foreach (var section in statuses.EnumerateObject())
                if (Str(section.Value) == "implemented" && Sections.TryGetValue(section.Name, out var at)
                    && At(at.SymbolTable ? At(root, "symbol_tables") : root, at.Key).ValueKind is JsonValueKind.Undefined)
                    Offender(section.Name, "marked implemented but IR emitted no such key");
        var entities = At(root, "entities");
        if (Int(At(coverage, "modelspace_count_from_native")) is { } model && entities.ValueKind is JsonValueKind.Array)
        {
            var paper = Int(At(coverage, "paperspace_count_from_native")) ?? 0;
            if (model + paper != entities.GetArrayLength())
                Offender("entities", $"the engine counted {model} in model space and {paper} in paper space but len(entities)={entities.GetArrayLength()}");
        }
        return Gate(id, said.Count == 0 ? "pass" : "fail", about,
            said.Count == 0 ? "coverage flags are honest (no fake-success contradiction)" : $"fake-success contradiction(s): {string.Join("; ", said)}",
            actual: new JsonObject { ["contradictions"] = found }, compare: "eq", evidence: ir.Path);
    }
}
