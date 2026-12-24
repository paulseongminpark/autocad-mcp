using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Interop = Autodesk.AutoCAD.Runtime.Interop;

namespace AutocadMcp.Engine.Ops;

static unsafe class Styles
{
    static readonly string[] Named = ["Dimblk", "Dimblk1", "Dimblk2", "Dimldrblk", "Dimltype", "Dimltex1", "Dimltex2", "Dimtxsty"];
    static readonly nint Acdb = NativeLibrary.Load(Libraries.Acdb);

    [Op("write.dimstyle.create", "Create a dimension style, or change only the given variables of an existing one", Writes = true)]
    static object DimStyle(Job job, string name, double? dimmzf = null, double? dimaltmzf = null, string? dimmzs = null, string? dimaltmzs = null, [Rest(typeof(DimStyleTableRecord), "Dim")] Dictionary<PropertyInfo, JsonElement>? vars = null)
    {
        var problems = new List<string>();
        return Tables.Upsert<DimStyleTableRecord>(job, job.Db.DimStyleTableId, name, "dimstyles_after", (style, _) =>
        {
            Factor("Dimmzf", dimmzf);
            Factor("Dimaltmzf", dimaltmzf);
            Suffix("Dimmzs", dimmzs);
            Suffix("Dimaltmzs", dimaltmzs);
            foreach (var (property, json) in vars!.OrderBy(v => Array.IndexOf(Named, v.Key.Name)))
                if (Value(property, json) is { } value)
                    property.SetMethod!.Invoke(style, BindingFlags.DoNotWrapExceptions, null, [value], null);

            void Factor(string variable, double? value)
            {
                if (value is { } number) Interop.Check(((delegate* unmanaged<nint, double, int>)Setter(variable, "N"))(style.UnmanagedObject, number));
            }

            void Suffix(string variable, string? value)
            {
                if (value is not null) Interop.Check(SetText(style, variable, value));
            }

            object? Value(PropertyInfo property, JsonElement json)
            {
                try
                {
                    if (property.PropertyType == typeof(Color)) return Color.FromColorIndex(ColorMethod.ByAci, json.Deserialize<short>(Wire.Options));
                    if (property.PropertyType == typeof(char)) return json.Deserialize<string>(Wire.Options)!.Cast<char?>().FirstOrDefault();
                    if (property.PropertyType == typeof(ObjectId)) return Reference(property.Name, json.Deserialize<string>(Wire.Options)!);
                    return json.Deserialize(property.PropertyType, Wire.Options);
                }
                catch (JsonException e) { throw new OpError("INVALID_ARGUMENT", $"{property.Name.ToLowerInvariant()}: {e.InnerException?.Message ?? e.Message}"); }
            }

            ObjectId? Reference(string variable, string value)
            {
                if (value.Length == 0) return null;
                if (variable.EndsWith("blk") || variable.StartsWith("Dimblk"))
                {
                    if (SetText(style, variable, value) != 0) Missing($"{variable.ToLowerInvariant()} '{value}' could not be resolved");
                    return null;
                }
                var isText = variable == "Dimtxsty";
                var id = isText ? Tables.Find(job, job.Db.TextStyleTableId, value) : Tables.Linetype(job, value);
                if (!id.IsNull) return id;
                Missing($"{variable.ToLowerInvariant()} '{value}' not found {(isText ? "in TEXTSTYLE table" : "and could not be loaded from acad.lin")}");
                return null;
            }

            void Missing(string what)
            {
                problems.Add(what);
                Warnings.Add(what);
            }
        }).With(new { resolution_error = string.Concat(problems.Select(p => p + "; ")) });
    }

    static nint Setter(string variable, string takes) => NativeLibrary.GetExport(Acdb, $"?set{variable}@AcDbDimStyleTableRecord@@UEAA?AW4ErrorStatus@Acad@@{takes}@Z");

    static int SetText(DimStyleTableRecord style, string variable, string value)
    {
        fixed (char* text = value) return ((delegate* unmanaged<nint, char*, int>)Setter(variable, "PEB_W"))(style.UnmanagedObject, text);
    }

    [Op("write.linetype.create", "Create a linetype, or change only the given properties of an existing one", Writes = true)]
    static object Linetype(Job job, string name, string? description = null, double[]? dashLengths = null) =>
        Tables.Upsert<LinetypeTableRecord>(job, job.Db.LinetypeTableId, name, "linetypes_after", (linetype, _) =>
        {
            if (description is not null) linetype.Comments = description;
            var dashes = dashLengths is { Length: > 0 } ? dashLengths : description is null ? null : [.. Enumerable.Range(0, linetype.NumDashes).Select(linetype.DashLengthAt)];
            if (dashes is null) return;
            if (dashes.Length > 12) throw new OpError("INVALID_ARGUMENT", $"AutoCAD keeps at most 12 dash_lengths, not {dashes.Length}");
            if (dashes.Length > 0 && dashes.All(d => d == 0)) throw new OpError("INVALID_ARGUMENT", "one of dash_lengths must differ from 0");
            linetype.NumDashes = dashes.Length;
            for (var i = 0; i < dashes.Length; i++) linetype.SetDashLengthAt(i, dashes[i]);
            linetype.PatternLength = dashes.Sum(Math.Abs);
        });

    [Op("write.textstyle.create", "Create a text style, or change only the given properties of an existing one", Writes = true)]
    static object TextStyle(Job job, string name, string? fontFile = null, string? bigFontFile = null, double? height = null, double? widthFactor = null, double? obliqueAngle = null, bool? isShapeFile = null, bool? isVertical = null) =>
        Tables.Upsert<TextStyleTableRecord>(job, job.Db.TextStyleTableId, name, "textstyles_after", (style, _) =>
        {
            if (fontFile is not null) style.FileName = fontFile;
            if (bigFontFile is not null) style.BigFontFileName = bigFontFile;
            if (height is { } size) style.TextSize = size;
            if (widthFactor is { } factor) style.XScale = factor;
            if (obliqueAngle is { } angle) style.ObliquingAngle = angle;
            if (isShapeFile is { } shapes) style.IsShapeFile = shapes;
            if (isVertical is { } vertical) style.IsVertical = vertical;
        });
}
