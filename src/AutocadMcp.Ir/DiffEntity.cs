using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace AutocadMcp.Ir;

readonly record struct DiffEntity(JsonElement Record, string? Handle, JsonElement DxfName, JsonElement Layer, JsonElement Space, JsonElement Bbox, JsonElement Geometry, JsonElement Xdata)
{
    public static readonly string[] Shown = ["color_index", "linetype", "lineweight", "true_color", "visible"];

    public string Order => Handle ?? "";

    public static DiffEntity Read(JsonElement record)
    {
        string? handle = null;
        JsonElement dxf = default, layer = default, space = default, bbox = default, geometry = default, xdata = default;
        foreach (var property in record.EnumerateObject())
        {
            if (property.NameEquals("handle")) handle = property.Value.Str();
            else if (property.NameEquals("dxf_name")) dxf = property.Value;
            else if (property.NameEquals("layer")) layer = property.Value;
            else if (property.NameEquals("space")) space = property.Value;
            else if (property.NameEquals("bbox")) bbox = property.Value;
            else if (property.NameEquals("geometry")) geometry = property.Value;
            else if (property.NameEquals("xdata")) xdata = property.Value;
        }
        return new DiffEntity(record, handle, dxf, layer, space, bbox, geometry, xdata);
    }

    public JsonElement Field(string name) => name switch
    {
        "bbox" => Bbox,
        "dxf_name" => DxfName,
        "geometry" => Geometry,
        "layer" => Layer,
        "xdata" => Xdata,
        _ => Record.Get(name)
    };

    public static List<string> Changes(in DiffEntity before, in DiffEntity after, bool dress = true)
    {
        var changed = new List<string>();
        if (JsonMarshal.GetRawUtf8Value(before.Record).SequenceEqual(JsonMarshal.GetRawUtf8Value(after.Record))) return changed;
        if (!DiffValues.Same(before.Bbox, after.Bbox)) changed.Add("bbox");
        if (!DiffValues.Same(before.DxfName, after.DxfName)) changed.Add("dxf_name");
        var parts = GeometryKeys(before.Geometry, after.Geometry);
        if (parts?.Count > 0 || parts is null && !DiffValues.Same(before.Geometry, after.Geometry)) changed.AddRange(["geometry", .. parts ?? []]);
        if (!DiffValues.Same(before.Layer, after.Layer)) changed.Add("layer");
        if (dress) changed.AddRange(Dress(before, after));
        changed.Sort(StringComparer.Ordinal);
        return changed;
    }

    public static IEnumerable<string> Dress(DiffEntity before, DiffEntity after)
    {
        if (!DiffValues.Same(before.Xdata, after.Xdata) && !Applications(before.Xdata, true).SequenceEqual(Applications(after.Xdata, true))) yield return "xdata";
        if (before.Record.Get("color_index").Absent() || after.Record.Get("color_index").Absent()) yield break;
        foreach (var name in Shown)
            if (!DiffValues.Same(before.Record.Get(name), after.Record.Get(name))) yield return name;
    }

    public static List<(string App, string Rows)> Applications(JsonElement xdata, bool everyNumberReal = false)
    {
        if (xdata.ValueKind is not JsonValueKind.Array) return [];
        var text = new StringBuilder();
        return [.. xdata.EnumerateArray().Where(block => block.ValueKind is JsonValueKind.Object).Select(block =>
        {
            var app = block.Get("app");
            var rows = block.Get("rows");
            if (rows.Absent()) rows = block.Get("items");
            text.Clear();
            if (rows.ValueKind is JsonValueKind.Array) DiffValues.Canonical(text, rows, everyNumberReal);
            else text.Append("[]");
            return (App: app.Str() ?? (app.Absent() ? "None" : app.GetRawText()), Rows: text.ToString());
        }).OrderBy(b => b.App + "'", StringComparer.Ordinal).ThenBy(b => b.Rows, StringComparer.Ordinal)];
    }

    static List<string>? GeometryKeys(JsonElement before, JsonElement after)
    {
        if (before.ValueKind is not JsonValueKind.Object || after.ValueKind is not JsonValueKind.Object) return null;
        var one_block = before.Get("block_record_handle").Str() is { } handle && handle == after.Get("block_record_handle").Str();
        return [.. before.EnumerateObject().Concat(after.EnumerateObject()).Select(p => p.Name).Distinct()
            .Where(k => !DiffValues.Same(before.Get(k), after.Get(k)) && !(one_block && DiffNames.AreRenumbered(before.Get(k).Str(), after.Get(k).Str())))
            .Select(k => "geometry." + k)
            .Order(StringComparer.Ordinal)];
    }
}

sealed record DiffPair(string Handle, DiffEntity Before, DiffEntity After, List<string> Changed);

sealed class DiffJoin
{
    public List<DiffEntity> Added { get; } = [];
    public List<DiffEntity> Removed { get; } = [];
    public List<DiffPair> Modified { get; } = [];
    public int Unchanged { get; private set; }

    public void Pair(string handle, in DiffEntity before, in DiffEntity after, List<string> changed)
    {
        if (changed.Count == 0) Unchanged++;
        else Modified.Add(new DiffPair(handle, before, after, changed));
    }
}
