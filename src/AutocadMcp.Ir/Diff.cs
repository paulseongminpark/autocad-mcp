using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AutocadMcp.Ir;

public enum DiffScope { ModelSpace, FullDatabase }

public static partial class Diff
{
    public const double LengthTolerance = 1e-6;

    public static JsonObject ByHandle(JsonElement before, JsonElement after, DiffScope scope = DiffScope.ModelSpace)
    {
        var (old, oldSkipped) = Entities(before, scope);
        var (now, nowSkipped) = Entities(after, scope);
        var oldProblems = new List<string>();
        var nowProblems = new List<string>();
        var oldByHandle = Index(old, oldProblems);
        var nowByHandle = Index(now, nowProblems);

        var join = new DiffJoin();
        join.Added.AddRange(nowByHandle.Where(e => !oldByHandle.ContainsKey(e.Key)).Select(e => e.Value));
        join.Removed.AddRange(oldByHandle.Where(e => !nowByHandle.ContainsKey(e.Key)).Select(e => e.Value));
        foreach (var (handle, was) in oldByHandle)
        {
            if (!nowByHandle.TryGetValue(handle, out var item)) continue;
            var changed = DiffEntity.Changes(was, item);
            if (changed.Count == 0) join.Unchanged++;
            else join.Modified.Add(new DiffPair(handle, was, item, changed));
        }

        var warnings = oldProblems.Select(p => "before IR: " + p).Concat(nowProblems.Select(p => "after IR: " + p)).ToList();
        var diagnostics = new JsonObject
        {
            ["comparison_basis"] = "handle",
            ["warnings"] = Warnings(warnings, before, after),
            ["errors"] = new JsonArray(),
            ["unjoinable_before"] = oldProblems.Count,
            ["unjoinable_after"] = nowProblems.Count
        };
        return Report(HandleId(scope, oldByHandle, nowByHandle), before, after, oldByHandle.Count, nowByHandle.Count, join, diagnostics, scope, oldSkipped, nowSkipped);
    }

    public static JsonObject ByGeometry(JsonElement before, JsonElement after, DiffScope scope = DiffScope.ModelSpace, double tolerance = LengthTolerance)
    {
        var (old, oldSkipped) = Entities(before, scope);
        var (now, nowSkipped) = Entities(after, scope);
        var requested = new DiffTolerance(tolerance);
        var join = DiffGeometry.Join(old, now, requested);
        var diagnostics = new JsonObject
        {
            ["comparison_basis"] = "geometry",
            ["geometry_tolerance"] = requested.Length,
            ["tolerance_profile"] = new JsonObject
            {
                ["length"] = requested.Length,
                ["angle"] = requested.Angle,
                ["scale"] = requested.Scale,
                ["large_coordinate_threshold"] = DiffTolerance.LargeCoordinate,
                ["large_coordinate_relative_tolerance"] = DiffTolerance.LargeCoordinateRelative
            },
            ["warnings"] = Warnings([], before, after),
            ["errors"] = new JsonArray()
        };
        var id = GeometryId(scope, old, now, requested.Widened(old.Concat(now)));
        return Report(id, before, after, old.Count, now.Count, join, diagnostics, scope, oldSkipped, nowSkipped);
    }

    static (List<DiffEntity>, int) Entities(JsonElement ir, DiffScope scope)
    {
        var list = ir.Get("entities");
        var kept = new List<DiffEntity>(list.ValueKind is JsonValueKind.Array ? list.GetArrayLength() : 0);
        var skipped = 0;
        if (list.ValueKind is not JsonValueKind.Array) return (kept, skipped);
        foreach (var record in list.EnumerateArray())
        {
            if (record.ValueKind is not JsonValueKind.Object) continue;
            var entity = DiffEntity.Read(record);
            if (scope is DiffScope.ModelSpace && entity.Space.Truthy() && entity.Space.Str() != "model") skipped++;
            else kept.Add(entity);
        }
        return (kept, skipped);
    }

    static SortedDictionary<string, DiffEntity> Index(List<DiffEntity> entities, List<string> problems)
    {
        var index = new SortedDictionary<string, DiffEntity>(StringComparer.Ordinal);
        for (var i = 0; i < entities.Count; i++)
        {
            var handle = entities[i].Handle;
            if (string.IsNullOrWhiteSpace(handle))
            {
                problems.Add($"entity at index {i} has no usable handle (cannot join)");
                continue;
            }
            if (index.ContainsKey(handle)) problems.Add($"duplicate handle '{handle}' (later occurrence kept)");
            index[handle] = entities[i];
        }
        return index;
    }

    static JsonArray Warnings(List<string> warnings, JsonElement before, JsonElement after)
    {
        foreach (var (label, ir) in new[] { ("before", before), ("after", after) })
        {
            var schema = ir.Get("schema");
            if (!Names.Is(schema.Str(), "dwg_graph_ir.v1"))
                warnings.Add($"{label} IR schema is {(schema.Str() is { } text ? $"'{text}'" : schema.Absent() ? "None" : schema.GetRawText())} (expected {Names.Of("dwg_graph_ir.v1")})");
        }
        return new JsonArray([.. warnings.Select(w => (JsonNode?)w)]);
    }

    static JsonObject Report(string id, JsonElement before, JsonElement after, int oldCount, int nowCount, DiffJoin join, JsonObject diagnostics, DiffScope scope, int oldSkipped, int nowSkipped)
    {
        var records = new List<(int Kind, string Handle, JsonObject Record)>();
        var byType = new JsonObject();
        var layers = new JsonArray();
        var shapes = new JsonArray();
        var boxes = new JsonArray();

        void Count(string dxf, string kind)
        {
            if (byType[dxf] is not JsonObject slot) byType[dxf] = slot = new JsonObject { ["added"] = 0, ["removed"] = 0, ["modified"] = 0 };
            slot[kind] = (int)slot[kind]! + 1;
        }

        void Whole(List<DiffEntity> entities, int kind, string change)
        {
            foreach (var entity in entities.OrderBy(e => e.Order, StringComparer.Ordinal))
            {
                var dxf = Text(entity.DxfName);
                var record = new JsonObject { ["handle"] = entity.Order, ["change"] = change };
                if (dxf.Length > 0) record["dxf_name"] = dxf;
                if (entity.Layer.Str() is { } layer) record["layer"] = layer;
                records.Add((kind, entity.Order, record));
                Count(dxf, change);
            }
        }

        Whole(join.Added, 0, "added");
        Whole(join.Removed, 1, "removed");
        foreach (var (handle, was, item, changed) in join.Modified)
        {
            var dxf = Text(item.DxfName.ValueKind is JsonValueKind.Undefined ? was.DxfName : item.DxfName);
            var record = new JsonObject { ["handle"] = handle, ["change"] = "modified", ["fields"] = Fields(was, item, changed) };
            if (dxf.Length > 0) record["dxf_name"] = dxf;
            if (item.Layer.Str() is { } layer) record["layer"] = layer;
            records.Add((2, handle, record));
            Count(dxf, "modified");
            if (changed.Contains("layer"))
                layers.Add((JsonNode)new JsonObject { ["handle"] = handle, ["dxf_name"] = dxf, ["before"] = Node(was.Layer), ["after"] = Node(item.Layer) });
            if (changed.Contains("geometry"))
                shapes.Add((JsonNode)new JsonObject { ["handle"] = handle, ["dxf_name"] = dxf, ["changed_keys"] = new JsonArray([.. changed.Where(f => f.StartsWith("geometry.", StringComparison.Ordinal)).Select(f => (JsonNode?)f)]) });
            if (changed.Contains("bbox"))
                boxes.Add((JsonNode)new JsonObject { ["handle"] = handle, ["dxf_name"] = dxf, ["before"] = Node(was.Bbox), ["after"] = Node(item.Bbox) });
        }

        diagnostics["pre_coverage_level"] = Node(before.Get("coverage_level"));
        diagnostics["post_coverage_level"] = Node(after.Get("coverage_level"));
        diagnostics["diff_scope"] = ScopeName(scope);
        diagnostics["scope_excluded_before"] = oldSkipped;
        diagnostics["scope_excluded_after"] = nowSkipped;
        if (scope is DiffScope.FullDatabase)
        {
            diagnostics["seed_baseline_excluded_before"] = oldSkipped;
            diagnostics["seed_baseline_excluded_after"] = nowSkipped;
        }

        var tables = Tables(before, after);
        return new JsonObject
        {
            ["schema"] = Names.Of("cad_diff.v1"),
            ["diff_id"] = id,
            ["before_ref"] = State(before, oldCount),
            ["after_ref"] = State(after, nowCount),
            ["changed_handles"] = new JsonArray([.. records.OrderBy(r => r.Kind).ThenBy(r => r.Handle, StringComparer.Ordinal).Select(r => (JsonNode?)r.Record)]),
            ["summary"] = new JsonObject
            {
                ["added"] = join.Added.Count,
                ["removed"] = join.Removed.Count,
                ["modified"] = join.Modified.Count,
                ["unchanged"] = join.Unchanged,
                ["entity_count_before"] = oldCount,
                ["entity_count_after"] = nowCount,
                ["by_type"] = byType,
                ["created_count"] = join.Added.Count,
                ["deleted_count"] = join.Removed.Count,
                ["modified_count"] = join.Modified.Count,
                ["unchanged_count"] = join.Unchanged,
                ["table_changes"] = tables.Count
            },
            ["diagnostics"] = diagnostics,
            ["layer_changes"] = layers,
            ["geometry_changes"] = shapes,
            ["bbox_changes"] = boxes,
            ["table_changes"] = tables
        };
    }

    static JsonArray Fields(in DiffEntity before, in DiffEntity after, List<string> changed)
    {
        var fields = new JsonArray();
        foreach (var name in changed.Where(f => !f.Contains('.')))
        {
            var entry = new JsonObject { ["field"] = name, ["before"] = Node(before.Field(name)), ["after"] = Node(after.Field(name)) };
            var parts = changed.Where(f => f.StartsWith(name + ".", StringComparison.Ordinal)).Select(f => (JsonNode?)f).ToArray();
            if (parts.Length > 0) entry["changed_subfields"] = new JsonArray(parts);
            fields.Add((JsonNode)entry);
        }
        return fields;
    }

    static string Text(JsonElement value) => value.Str() ?? "";

    static JsonNode? Node(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Undefined or JsonValueKind.Null => null,
        JsonValueKind.Object => JsonObject.Create(value.Clone()),
        JsonValueKind.Array => JsonArray.Create(value.Clone()),
        _ => JsonValue.Create(value.Clone())
    };

    static JsonObject State(JsonElement ir, int count)
    {
        var source = ir.Get("source");
        var name = new[] { "dwg_path", "dwg_name", "original_path" }.Select(k => source.Get(k)).FirstOrDefault(v => v.Truthy());
        var state = new JsonObject { ["kind"] = "ir", ["ref"] = name.Str() ?? (name.Absent() ? Names.Of("dwg_graph_ir.v1") : name.GetRawText()), ["entity_count"] = count };
        if (source.Get("sha256").Str() is { Length: > 0 } sha) state["sha256"] = sha;
        return state;
    }

    static string ScopeName(DiffScope scope) => scope is DiffScope.ModelSpace ? "modelspace_entities_only" : "full_database";

    static string HandleId(DiffScope scope, SortedDictionary<string, DiffEntity> before, SortedDictionary<string, DiffEntity> after)
    {
        using var hash = new DiffHash();
        hash.Text.Append("[\"handle\", \"").Append(ScopeName(scope)).Append('"');
        foreach (var side in new[] { before, after })
        {
            hash.Text.Append(", [");
            var first = true;
            foreach (var (handle, entity) in side)
            {
                hash.Text.Append(first ? "[" : ", [");
                DiffValues.Quote(hash.Text, handle);
                foreach (var value in new[] { entity.DxfName, entity.Layer, entity.Bbox, entity.Geometry })
                    DiffValues.Canonical(hash.Text.Append(", "), value);
                var applications = DiffEntity.Applications(entity.Xdata);
                for (var i = 0; i < applications.Count; i++)
                {
                    hash.Text.Append(i == 0 ? ", [[" : ", [");
                    DiffValues.Quote(hash.Text, applications[i].App);
                    hash.Text.Append(", ").Append(applications[i].Rows).Append(']');
                }
                if (applications.Count > 0) hash.Text.Append(']');
                hash.Text.Append(']');
                first = false;
                hash.Spill();
            }
            hash.Text.Append(']');
        }
        hash.Text.Append(']');
        return hash.Id();
    }

    static string GeometryId(DiffScope scope, List<DiffEntity> before, List<DiffEntity> after, DiffTolerance tolerance)
    {
        using var hash = new DiffHash();
        hash.Text.Append("geometry|").Append(ScopeName(scope));
        var text = new StringBuilder();
        foreach (var side in new[] { before, after })
        {
            var prints = side.Select(e =>
            {
                text.Clear();
                DiffValues.Canonical(text, e.DxfName);
                DiffValues.Canonical(text.Append('\u0001'), e.Layer);
                tolerance.Quantized(text.Append('\u0001'), e.Geometry);
                return text.ToString();
            }).Order(StringComparer.Ordinal);
            hash.Text.Append('\u0002');
            foreach (var print in prints)
            {
                hash.Text.Append(print).Append('\u0003');
                hash.Spill();
            }
        }
        return hash.Id();
    }

    sealed class DiffHash : IDisposable
    {
        readonly IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        public StringBuilder Text { get; } = new();

        public void Spill()
        {
            if (Text.Length < 1 << 16 || char.IsHighSurrogate(Text[^1])) return;
            Flush();
        }

        void Flush()
        {
            hash.AppendData(Encoding.UTF8.GetBytes(Text.ToString()));
            Text.Clear();
        }

        public string Id()
        {
            Flush();
            return "diff-" + Convert.ToHexStringLower(hash.GetHashAndReset())[..16];
        }

        public void Dispose() => hash.Dispose();
    }
}
