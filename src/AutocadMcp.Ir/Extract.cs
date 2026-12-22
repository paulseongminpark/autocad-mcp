using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AutocadMcp.Ir;

public static class Extract
{
    const string Schema = "dwg_geometry_extract.v1";

    static readonly Dictionary<string, string> Types = new()
    {
        ["AcDb3dPolyline"] = "POLYLINE3D",
        ["AcDbAttributeDefinition"] = "TEXT",
        ["AcDbArcDimension"] = "ARC_DIMENSION",
        ["AcDbRadialDimensionLarge"] = "LARGE_RADIAL_DIMENSION",
        ["AcDbPlaneSurface"] = "PLANESURFACE",
        ["AcDbExtrudedSurface"] = "EXTRUDEDSURFACE",
        ["AcDbRevolvedSurface"] = "REVOLVEDSURFACE",
        ["AcDbSweptSurface"] = "SWEPTSURFACE",
        ["AcDbLoftedSurface"] = "LOFTEDSURFACE",
        ["AcDbSubDMesh"] = "MESH",
        ["AcDbFcf"] = "TOLERANCE",
        ["AcDbHelix"] = "HELIX",
        ["AcDbLight"] = "LIGHT",
        ["AcDbShape"] = "SHAPE",
        ["AcDbSection"] = "SECTIONOBJECT",
        ["AcDbPdfReference"] = "PDFUNDERLAY",
        ["AcDbDwfReference"] = "DWFUNDERLAY",
        ["AcDbDgnReference"] = "DGNUNDERLAY",
        ["AcDbProxyEntity"] = "ACAD_PROXY_ENTITY"
    };

    public static JsonObject Write(GraphAnswer graph, string drawing, IReadOnlyDictionary<string, string> dynamicNames, Stream to)
    {
        var types = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var supported = 0;
        using var w = new Utf8JsonWriter(to, Json.PrettyWriter);
        w.WriteStartObject();
        w.WriteString("schema", Names.Of(Schema));
        w.WriteString("route", "dwg_truth_autocad");
        w.WriteString("status", "ok");
        w.WriteStartObject("source");
        w.WriteString("dwg_name", Path.GetFileName(drawing));
        w.WriteString("dwg_path", drawing);
        w.WriteEndObject();
        w.WriteStartArray("entities");
        foreach (var at in graph.Entities)
        {
            var entity = JsonElement.Parse(graph.At(at));
            if (Text(entity, "space") != "model") continue;
            var type = TypeOf(entity);
            types[type] = types.GetValueOrDefault(type) + 1;
            if (Entity(w, entity, type, dynamicNames)) supported++;
            if (w.BytesPending > 1 << 16) w.Flush();
        }
        w.WriteEndArray();
        var count = types.Values.Sum();
        var summary = new JsonObject
        {
            ["space"] = "Model",
            ["modelspace_count"] = count,
            ["entities_by_type"] = new JsonObject(types.Select(t => KeyValuePair.Create(t.Key, (JsonNode?)t.Value))),
            ["supported_geometry_count"] = supported,
            ["unsupported_geometry_count"] = count - supported
        };
        w.WritePropertyName("summary");
        summary.WriteTo(w);
        w.WriteEndObject();
        return summary;
    }

    static string TypeOf(JsonElement entity)
    {
        if (entity.TryGetProperty("definition_to_owner_transform", out _)) return "INSERT";
        return Types.GetValueOrDefault(Text(entity, "dxf_name")!) ?? Kind.Of(JsonMarshal.GetRawUtf8Value(entity.GetProperty("dxf_name"))).Type;
    }

    static bool Entity(Utf8JsonWriter w, JsonElement entity, string type, IReadOnlyDictionary<string, string> dynamicNames)
    {
        w.WriteStartObject();
        w.WriteString("handle", Text(entity, "handle"));
        w.WriteString("type", type);
        w.WriteString("layer", Text(entity, "layer"));
        w.WriteString("layout", "Model");
        Copy(w, entity, "color_index", "linetype");
        w.WriteStartArray("xdata");
        if (entity.TryGetProperty("xdata", out var blocks))
            foreach (var block in blocks.EnumerateArray())
            {
                Value(w, 1001, block.GetProperty("app").GetString()!);
                foreach (var row in block.GetProperty("rows").EnumerateArray()) Value(w, row.GetProperty("code").GetInt32(), Said(row.GetProperty("value")));
            }
        w.WriteEndArray();
        w.WriteStartObject("geometry");
        var supported = Geometry(w, entity, type, dynamicNames);
        w.WriteEndObject();
        w.WriteEndObject();
        return supported;
    }

    static string Said(JsonElement value) =>
        value.ValueKind == JsonValueKind.Array ? $"({string.Join(',', value.EnumerateArray().Select(v => v.GetRawText()))})" : value.ToString();

    static void Value(Utf8JsonWriter w, int code, string value)
    {
        w.WriteStartObject();
        w.WriteNumber("type_code", code);
        w.WriteString("value", value);
        w.WriteEndObject();
    }

    static bool Geometry(Utf8JsonWriter w, JsonElement e, string type, IReadOnlyDictionary<string, string> dynamicNames)
    {
        var kind = type switch
        {
            "LINE" => "line",
            "ARC" => "arc",
            "CIRCLE" => "circle",
            "LWPOLYLINE" or "POLYLINE3D" => "polyline",
            "POLYLINE" when Text(e, "dxf_name") == "AcDb2dPolyline" => "polyline",
            "INSERT" => "block_reference",
            "TEXT" => "text",
            "MTEXT" => "mtext",
            "HATCH" => "hatch",
            _ when Text(e, "dxf_name")!.EndsWith("Dimension", StringComparison.Ordinal) || type == "LARGE_RADIAL_DIMENSION" => "dimension",
            _ => "unsupported"
        };
        w.WriteString("kind", kind);
        switch (kind)
        {
            case "line": Points(w, e, "start", "end"); break;
            case "arc" or "circle":
                Points(w, e, "center");
                Copy(w, e, "radius", "start_angle", "end_angle");
                break;
            case "polyline":
                Copy(w, e, "closed");
                Vertices(w, e.GetProperty("vertices"), type == "LWPOLYLINE");
                break;
            case "block_reference": Insert(w, e, dynamicNames); break;
            case "text" or "mtext":
                Points(w, e, "position", "alignment_point");
                Copy(w, e, "is_default_alignment", "horizontal_mode", "vertical_mode", "text", "height", "rotation");
                break;
            case "dimension": Copy(w, e, "measurement"); break;
            case "hatch": Copy(w, e, "loop_count"); break;
        }
        return kind != "unsupported";
    }

    static void Vertices(Utf8JsonWriter w, JsonElement vertices, bool wide)
    {
        w.WriteStartArray("vertices");
        foreach (var v in vertices.EnumerateArray())
        {
            w.WriteStartObject();
            if (v.ValueKind == JsonValueKind.Array) Point(w, "point", v);
            else
            {
                Points(w, v, "point");
                Copy(w, v, "bulge");
                if (wide)
                    foreach (var width in (string[])["start_width", "end_width"]) w.WriteNumber(width, v.TryGetProperty(width, out var given) ? given.GetDouble() : 0);
            }
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    static void Insert(Utf8JsonWriter w, JsonElement e, IReadOnlyDictionary<string, string> dynamicNames)
    {
        Points(w, e, "position", "scale");
        Copy(w, e, "block_name");
        var evaluated = e.TryGetProperty("instance_semantics", out var how) && how.TryGetProperty("dynamic_evaluated_btr_handle", out var block) && block.ValueKind == JsonValueKind.String;
        if ((evaluated ? dynamicNames.GetValueOrDefault(Text(e, "handle")!) : Text(e, "block_name")) is { Length: > 0 } effective) w.WriteString("effective_name", effective);
        Copy(w, e, "rotation");
        if (e.TryGetProperty("definition_to_owner_transform", out var transform))
        {
            w.WritePropertyName("transform");
            transform.WriteTo(w);
        }
        w.WriteStartArray("attributes");
        foreach (var attribute in e.GetProperty("attributes").EnumerateArray())
        {
            w.WriteStartObject();
            w.WriteString("tag", Text(attribute, "tag"));
            w.WriteString("text", Text(attribute, "value"));
            Points(w, attribute, "position");
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    static void Copy(Utf8JsonWriter w, JsonElement from, params ReadOnlySpan<string> names)
    {
        foreach (var name in names)
            if (from.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null)
            {
                w.WritePropertyName(name);
                value.WriteTo(w);
            }
    }

    static void Points(Utf8JsonWriter w, JsonElement from, params ReadOnlySpan<string> names)
    {
        foreach (var name in names)
            if (from.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array) Point(w, name, value);
    }

    static void Point(Utf8JsonWriter w, string name, JsonElement at)
    {
        w.WriteStartObject(name);
        foreach (var (axis, i) in ((string, int)[])[("x", 0), ("y", 1), ("z", 2)])
        {
            w.WritePropertyName(axis);
            if (i < at.GetArrayLength()) at[i].WriteTo(w); else w.WriteNumberValue(0);
        }
        w.WriteEndObject();
    }

    static string? Text(JsonElement of, string name) => of.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
