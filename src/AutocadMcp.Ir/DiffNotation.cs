using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AutocadMcp.Ir;

static class DiffNotation
{
    const double Turn = 2 * Math.PI;
    static readonly double TurnRounded = DiffValues.Round(Turn, 6);

    public static DiffEntity Canonical(JsonElement record, DiffEntity entity)
    {
        var geometry = entity.Geometry;
        var rewritten = geometry.Get("kind").Str() switch
        {
            "hatch" => Hatch(geometry),
            "ellipse" => Ellipse(geometry),
            "spline" => Spline(record, geometry),
            _ => null
        };
        if (rewritten is null) return entity;
        using var document = JsonDocument.Parse(rewritten.ToJsonString());
        return entity with { Geometry = document.RootElement.Clone() };
    }

    static JsonObject Editable(JsonElement value) => JsonNode.Parse(value.GetRawText())!.AsObject();

    static JsonObject? Spline(JsonElement record, JsonElement geometry)
    {
        var control = record.Get("spline_control_points");
        var knots = record.Get("spline_knots");
        if (!control.Truthy() || !knots.Truthy()) return null;
        var canonical = Editable(geometry);
        canonical["control_points"] = JsonNode.Parse(control.GetRawText());
        canonical["knots"] = JsonNode.Parse(knots.GetRawText());
        canonical.Remove("fit_points");
        return canonical;
    }

    static JsonObject? Ellipse(JsonElement geometry)
    {
        if (Number(geometry.Get("start_angle")) is not { } start || Number(geometry.Get("end_angle")) is not { } end) return null;
        var sweep = Mod(end - start);
        if (Math.Abs(end - start) >= Turn - 1e-6 && (sweep <= 1e-6 || sweep >= Turn - 1e-6)) sweep = Turn;
        var from = Folded(start);
        var canonical = Editable(geometry);
        canonical["start_angle"] = from;
        canonical["end_angle"] = DiffValues.Round(from + DiffValues.Round(sweep, 6), 6);
        return canonical;
    }

    static double Mod(double angle)
    {
        var left = angle % Turn;
        return left < 0 ? left + Turn : left;
    }

    static double Folded(double angle)
    {
        var folded = DiffValues.Round(Mod(angle), 6);
        return folded >= TurnRounded ? 0 : folded;
    }

    static double? Number(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Number => value.GetDouble(),
        JsonValueKind.True => 1,
        JsonValueKind.False => 0,
        JsonValueKind.String => double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : null,
        _ => null
    };

    static JsonObject? Hatch(JsonElement geometry)
    {
        var canonical = Editable(geometry);
        var changed = geometry.Get("pattern_definitions").Truthy() && Pattern(canonical, geometry);
        if (canonical.ContainsKey("is_associative") && !Truthy(canonical["assoc_source_handles"]))
            changed |= canonical.Remove("is_associative");
        if (canonical["assoc_source_handles"] is JsonArray { Count: > 0 } sources)
        {
            canonical.Remove("assoc_source_handles");
            canonical["assoc_loop_source_counts"] = new JsonArray([.. sources.Select(loop => (JsonNode?)(loop is JsonArray handles ? handles.Count : -1))]);
            changed = true;
        }
        if (canonical["loops"] is JsonArray { Count: > 0 } loops)
            changed |= Loops(loops, canonical["assoc_loop_source_counts"] as JsonArray);
        return changed ? canonical : null;
    }

    static bool Truthy(JsonNode? node) => node switch
    {
        null => false,
        JsonArray list => list.Count > 0,
        JsonObject map => map.Count > 0,
        _ => node.GetValueKind() switch
        {
            JsonValueKind.False => false,
            JsonValueKind.Number => node.GetValue<double>() != 0,
            JsonValueKind.String => node.GetValue<string>().Length > 0,
            _ => true
        }
    };

    static bool Loops(JsonArray loops, JsonArray? sourceCounts)
    {
        var changed = false;
        for (var i = 0; i < loops.Count; i++)
        {
            if (loops[i] is not JsonObject loop) continue;
            changed |= DiffLoops.RotateVertices(loop);
            changed |= DiffLoops.SplitSplines(loop);
            if (sourceCounts is null || i >= sourceCounts.Count || sourceCounts[i]!.GetValue<int>() <= 0) continue;
            if (loop["edges"] is JsonArray { Count: > 0 } edges && edges.All(e => e is JsonObject edge && edge["type"] is JsonValue type && type.TryGetValue(out string? name) && name is "spline" or "spline_bezier"))
            {
                loop["edges"] = new JsonArray(new JsonObject { ["type"] = "spline_chain_derived" });
                changed = true;
            }
        }
        return changed;
    }

    static bool Pattern(JsonObject canonical, JsonElement geometry)
    {
        if (Number(geometry.Get("pattern_type")) is not { } type || Number(geometry.Get("pattern_scale")) is not { } scale) return false;
        if (canonical["pattern_definitions"] is not JsonArray rows) return false;
        canonical.Remove("pattern_type");

        var magnitude = 0.0;
        foreach (var row in rows.OfType<JsonObject>())
        {
            if (row["offset"] is JsonArray offset) magnitude = Math.Max(magnitude, Largest(offset.Take(2)));
            if (row["dashes"] is JsonArray dashes) magnitude = Math.Max(magnitude, Largest(dashes));
        }
        var baked = scale > 1 && magnitude > 0 ? magnitude > Math.Sqrt(scale) : type == 1 && scale != 0;
        var divisor = baked && scale != 0 ? scale : 1;
        JsonNode? Unit(JsonNode? value) => AsNumber(value) is { } n ? DiffValues.Round(n / divisor, 6) : value?.DeepClone();

        var first = rows.Count > 0 && rows[0] is JsonObject head ? Pair(head["base"]) : null;
        var origin = Pair(canonical["pattern_origin"]) ?? (0, 0);
        canonical.Remove("pattern_origin");
        var originDivisor = scale != 0 ? scale : divisor;
        var phase = first ?? (0, 0);
        canonical["pattern_phase"] = new JsonArray(
            DiffValues.Round(phase.X / divisor + origin.X / originDivisor, 6),
            DiffValues.Round(phase.Y / divisor + origin.Y / originDivisor, 6));

        foreach (var row in rows.OfType<JsonObject>())
        {
            if (AsNumber(row["angle"]) is { } angle) row["angle"] = Folded(angle);
            foreach (var key in (string[])["base", "offset", "dashes"])
            {
                if (row[key] is not JsonArray values) continue;
                if (key == "base" && first is { } start && Pair(values) is { } own)
                    row[key] = new JsonArray([.. new JsonNode?[] { own.X - start.X, own.Y - start.Y }.Concat(values.Skip(2)).Select(Unit)]);
                else
                    row[key] = new JsonArray([.. values.Select(Unit)]);
            }
        }
        return true;
    }

    static double? AsNumber(JsonNode? node) => node is JsonValue value && value.GetValueKind() is JsonValueKind.Number ? value.GetValue<double>() : null;

    static double Largest(IEnumerable<JsonNode?> values) => values.Select(v => Math.Abs(AsNumber(v) ?? 0)).DefaultIfEmpty().Max();

    static (double X, double Y)? Pair(JsonNode? node) =>
        node is JsonArray { Count: >= 2 } list && AsNumber(list[0]) is { } x && AsNumber(list[1]) is { } y ? (x, y) : null;
}
