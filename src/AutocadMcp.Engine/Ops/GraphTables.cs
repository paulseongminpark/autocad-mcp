using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using static AutocadMcp.Engine.Ops.ObjectReading;

namespace AutocadMcp.Engine.Ops;

sealed class GraphTables(Utf8JsonWriter w, GraphCoverage coverage)
{
    static readonly PropertyInfo[] DimensionVariables = [.. typeof(DimStyleTableRecord).GetProperties().Where(p => p.Name.StartsWith("Dim"))];

    public void Write(Database db, bool multilines)
    {
        using var _ = w.Object("symbol_tables");
        Table<LayerTableRecord>("layers", db.LayerTableId, r => w
            .Put("color_index", r.Color.ColorIndex).Put("linetype", Name(r.LinetypeObjectId)).Put("lineweight", (int)r.LineWeight)
            .Put("frozen", r.IsFrozen).Put("off", r.IsOff).Put("locked", r.IsLocked).Put("plottable", r.IsPlottable).Put("is_xref_dependent", r.IsDependent));
        Table<LinetypeTableRecord>("linetypes", db.LinetypeTableId, Dashes);
        Table<TextStyleTableRecord>("text_styles", db.TextStyleTableId, r => w
            .Put("font_file", r.FileName).Put("big_font_file", r.BigFontFileName)
            .Put("typeface", r.Font.TypeFace).Put("bold", r.Font.Bold).Put("italic", r.Font.Italic).Put("height", r.TextSize).Put("width_factor", r.XScale)
            .Put("oblique_angle", r.ObliquingAngle).Put("is_shape_file", r.IsShapeFile).Put("is_vertical", r.IsVertical));
        Table<DimStyleTableRecord>("dim_styles", db.DimStyleTableId, DimensionStyle);
        Table<ViewportTableRecord>("viewports", db.ViewportTableId, r => View(r)
            .PutXY("lower_left", r.LowerLeftCorner).PutXY("upper_right", r.UpperRightCorner).Put("ucs_follow_mode", r.UcsFollowMode).Put("circle_sides", r.CircleSides)
            .Put("grid_enabled", r.GridEnabled).Put("snap_enabled", r.SnapEnabled).Put("snap_angle", r.SnapAngle).Put("ucs_per_viewport", r.UcsSavedWithViewport));
        Table<RegAppTableRecord>("app_ids", db.RegAppTableId, _ => { });
        Table<UcsTableRecord>("ucs", db.UcsTableId, r => w.PutXYZ("origin", r.Origin).PutXYZ("x_axis", r.XAxis).PutXYZ("y_axis", r.YAxis));
        Table<ViewTableRecord>("views", db.ViewTableId, r => View(r)
            .Put("lens_length", r.LensLength).Put("perspective_enabled", r.PerspectiveEnabled)
            .Put("front_clip_distance", r.FrontClipDistance).Put("front_clip_enabled", r.FrontClipEnabled)
            .Put("back_clip_distance", r.BackClipDistance).Put("back_clip_enabled", r.BackClipEnabled));
        MultilineStyles(db, multilines);
    }

    void MultilineStyles(Database db, bool used)
    {
        using var styles = db.MLStyleDictionaryId.Read<DBDictionary>();
        if (styles is null || styles.Count < 2 && !used) return;
        using var _ = w.List("mline_styles");
        foreach (var entry in styles)
        {
            using var style = entry.Value.Read<MlineStyle>();
            if (style is null) coverage.Missing();
            else using (w.Object()) Multilines.Describe(w, style, Name);
        }
    }

    void Table<T>(string name, ObjectId tableId, Action<T> more) where T : SymbolTableRecord
    {
        using var table = tableId.Read<SymbolTable>();
        using var _ = w.List(name);
        if (table is null) return;
        foreach (var id in table)
        {
            using var record = id.Read<T>();
            if (record is null) continue;
            coverage[name]++;
            using (w.Object())
            {
                w.Put("handle", record.Handle).Put("name", record.Name);
                more(record);
            }
        }
    }

    Utf8JsonWriter View(AbstractViewTableRecord r) => w
        .PutXY("center", r.CenterPoint).Put("height", r.Height).Put("width", r.Width).PutXYZ("target", r.Target).PutXYZ("view_direction", r.ViewDirection).Put("twist", r.ViewTwist);

    void Dashes(LinetypeTableRecord r)
    {
        w.Put("description", r.Comments).Put("pattern_length", r.PatternLength).Put("is_scaled_to_fit", r.IsScaledToFit).Put("dash_lengths", r.NumDashes, r.DashLengthAt);
        if (r.NumDashes == 0) return;
        using var _ = w.List("dashes");
        for (var i = 0; i < r.NumDashes; i++)
            using (w.Object())
            {
                w.Put("length", r.DashLengthAt(i));
                if (Ask(() => r.TextAt(i), out var text) && !string.IsNullOrEmpty(text)) w.Put("text", text);
                var style = r.ShapeStyleAt(i);
                if (!style.IsNull)
                    w.Put("shape", true).Put("shape_number", r.ShapeNumberAt(i)).Put("shape_style_handle", style).Put("shape_scale", r.ShapeScaleAt(i))
                        .Put("shape_rotation", r.ShapeRotationAt(i)).Put("shape_is_ucs_oriented", r.ShapeIsUcsOrientedAt(i));
            }
    }

    void DimensionStyle(DimStyleTableRecord r)
    {
        foreach (var variable in DimensionVariables)
        {
            var name = variable.Name.ToLowerInvariant();
            _ = variable.GetValue(r) switch
            {
                bool v => w.Put(name, v),
                double v => w.Put(name, v),
                Color v => w.Put(name, v.ColorIndex),
                ObjectId v => w.Put(name, Name(v)),
                int or LineWeight => w.Put(name, Convert.ToInt32(variable.GetValue(r))),
                var v => w.Put(name, v?.ToString() ?? "")
            };
        }
        w.Put("dimmzf", SubUnitScale(r.UnmanagedObject)).Put("dimaltmzf", AlternateSubUnitScale(r.UnmanagedObject))
            .Put("dimmzs", Marshal.PtrToStringUni(SubUnitSuffix(r.UnmanagedObject)) ?? "").Put("dimaltmzs", Marshal.PtrToStringUni(AlternateSubUnitSuffix(r.UnmanagedObject)) ?? "");
    }

    static string Name(ObjectId id)
    {
        using var record = id.Read<SymbolTableRecord>();
        return record?.Name ?? "";
    }

    [DllImport(Libraries.Acdb, EntryPoint = "?dimmzf@AcDbDimStyleTableRecord@@UEBANXZ")] static extern double SubUnitScale(nint style);
    [DllImport(Libraries.Acdb, EntryPoint = "?dimaltmzf@AcDbDimStyleTableRecord@@UEBANXZ")] static extern double AlternateSubUnitScale(nint style);
    [DllImport(Libraries.Acdb, EntryPoint = "?dimmzs@AcDbDimStyleTableRecord@@UEBAPEB_WXZ")] static extern nint SubUnitSuffix(nint style);
    [DllImport(Libraries.Acdb, EntryPoint = "?dimaltmzs@AcDbDimStyleTableRecord@@UEBAPEB_WXZ")] static extern nint AlternateSubUnitSuffix(nint style);
}
