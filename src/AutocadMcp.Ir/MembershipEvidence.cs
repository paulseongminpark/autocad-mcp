using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AutocadMcp.Ir;

public sealed record Evidence(string Path, string Sha256)
{
    public JsonObject Json => new() { ["path"] = Path, ["sha256"] = Sha256 };
}

public static class MembershipEvidence
{
    static readonly string[] Counts =
    [
        "native_source_entity_templates", "expected_source_segments", "native_visible_source_segments", "clipped_away_source_segments",
        "excluded_curved_source_segments", "excluded_degenerate_source_segments", "excluded_unsupported_entity_templates"
    ];

    public static JsonArray Targets(JsonElement found)
    {
        var root = Text(found, "root_def_handle");
        var shown = found.GetProperty("records").EnumerateArray().ToLookup(r => Text(r, "source_layer"), r => SegmentId(root, r));
        return new([.. found.GetProperty("layer_summary").EnumerateArray().Select(Target)]);

        JsonNode Target(JsonElement summary, int i)
        {
            var layer = Text(summary, "layer");
            var target = new JsonObject { ["target_id"] = $"target-{i + 1:000}", ["layer"] = layer };
            foreach (var count in Counts) target[count] = summary.GetProperty(count).GetInt32();
            target["native_visible_segment_ids"] = new JsonArray([.. shown[layer].Order(StringComparer.Ordinal).Select(id => JsonValue.Create(id))]);
            return target;
        }
    }

    public static string SegmentId(string root, JsonElement record)
    {
        var path = Hash("MODELSPACE_ROOT", root);
        foreach (var step in record.GetProperty("lineage_path").EnumerateArray())
            path = Hash(path, Text(step, "insert_entity_handle"), Text(step, "target_def_handle"), Text(step, "array_row_index"), Text(step, "array_col_index"));
        return Hash(path, Text(record, "source_entity_handle"), Text(record, "subentity_ordinal"), Text(record, "clip_fragment_ordinal"));
    }

    public static JsonObject Oracle(string drawing, string scope, string receipt, IEnumerable<Evidence> evidence, JsonArray targets) => new()
    {
        ["schema"] = Names.Of("e2.target_population_oracle.v1"),
        ["oracle"] = "autocad.native_display_membership.v1",
        ["status"] = "OBSERVED",
        ["claim_scope"] = "instrument_observation_only",
        ["producer_receipt_required"] = true,
        ["producer_receipt_path"] = receipt,
        ["downstream_experiment_guard_required"] = true,
        ["drawing_id"] = drawing,
        ["geometry_scope"] = scope,
        ["evidence"] = new JsonArray([.. evidence.Select(e => e.Json)]),
        ["targets"] = targets
    };

    public static JsonObject Binding(Evidence source, string scope, string context, Evidence answer, Evidence engine) => new()
    {
        ["schema"] = Names.Of("e2.native_display_binding.v1"),
        ["source_path"] = source.Path,
        ["source_sha256"] = source.Sha256,
        ["staged_path"] = source.Path,
        ["geometry_scope"] = scope,
        ["native_job_out_path"] = answer.Path,
        ["native_job_out_sha256"] = answer.Sha256,
        ["attended_final_receipt"] = engine.Json,
        ["native_build_manifest"] = engine.Json,
        ["execution_context"] = context
    };

    static string Text(JsonElement of, string name) => of.GetProperty(name).ToString();

    static string Hash(params ReadOnlySpan<string> parts)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> length = stackalloc byte[8];
        foreach (var part in parts)
        {
            var bytes = Encoding.UTF8.GetBytes(part);
            BinaryPrimitives.WriteInt64BigEndian(length, bytes.Length);
            hash.AppendData(length);
            hash.AppendData(bytes);
        }
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }
}
