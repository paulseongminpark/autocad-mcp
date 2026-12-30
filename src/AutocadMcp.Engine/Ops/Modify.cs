using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using static AutocadMcp.Engine.Ops.Entities;

namespace AutocadMcp.Engine.Ops;

static class Modify
{
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    sealed record Datum(int? Code, JsonElement Value);

    [Op("modify.entity.transform", "Scale, then rotate, then move an entity alone; modify.entity.stretch also takes along the ends of the walls that meet it", Writes = true)]
    static object Transform(Job job, string handle, Vector3d? translate = null, [Description("Radians around z")] double? rotate = null, double? scale = null, [Description("Center of scale and rotate")] Point3d pivot = default)
    {
        var motion = Motion(translate, rotate, scale, pivot);
        if (translate is null && rotate is null && scale is null) throw new OpError("MISSING_ARG", "translate, rotate or scale is required");
        var entity = job.Edit<Entity>(handle);
        Try("", () => OleFrames.Transform(entity, motion), errorstatus => new { transformed = false, errorstatus, handle });
        return new { transformed = true, errorstatus = 0, handle };
    }

    [Op("modify.entity.copy_transformed", "Copy an entity into model space, scaled, then rotated, then moved", Writes = true, Settles = true)]
    static object CopyTransformed(Job job, string handle, Vector3d? translate = null, [Description("Radians around z")] double? rotate = null, double? scale = null, [Description("Center of scale and rotate")] Point3d pivot = default)
    {
        var motion = Motion(translate, rotate, scale, pivot);
        var source = job.Source<Entity>(handle).ObjectId;
        var copy = Try("COPY_FAILED", () =>
        {
            var made = Clones.Make(job, [source], SymbolUtilityServices.GetBlockModelSpaceId(job.Db))[0];
            OleFrames.Transform(job.Open<Entity>(made, true), motion);
            return made;
        });
        return new { created = true, errorstatus = 0, source = handle, handle = copy, modelspace_entities_after = job.ModelSpaceCount };
    }

    static Matrix3d Motion(Vector3d? translate, double? rotate, double? scale, Point3d pivot) => scale == 0 ? throw new OpError("INVALID_ARGUMENT", "scale must not be 0")
        : Matrix3d.Displacement(translate ?? default) * Matrix3d.Rotation(rotate ?? 0, Vector3d.ZAxis, pivot) * Matrix3d.Scaling(scale ?? 1, pivot);

    [Op("modify.entity.common", "Change an entity's layer, color or linetype", Writes = true)]
    static object Common(Job job, string handle, [Description("Created when it does not exist")] string setLayer = "", [Description("0 ByBlock, 1-255, 256 ByLayer")] int? setColorIndex = null, string setLinetype = "")
    {
        if (setLayer.Length == 0 && setColorIndex is null && setLinetype.Length == 0) throw new OpError("MISSING_ARG", "set_layer, set_color_index or set_linetype is required");
        var entity = job.Edit<Entity>(handle);
        if (setLayer.Length > 0) entity.LayerId = job.Layer(setLayer);
        if (setColorIndex is { } color) entity.ColorIndex = color is >= 0 and <= 256 ? color : throw new OpError("INVALID_ARGUMENT", "set_color_index must be from 0 to 256");
        if (setLinetype.Length > 0)
        {
            var linetypes = job.Open<LinetypeTable>(job.Db.LinetypeTableId);
            entity.LinetypeId = linetypes.Has(setLinetype) ? linetypes[setLinetype] : throw new OpError("LINETYPE_NOT_FOUND", $"the drawing has no linetype '{setLinetype}'");
        }
        return new { modified = true, layer_set = setLayer.Length > 0, color_set = setColorIndex is not null, linetype_set = setLinetype.Length > 0, handle };
    }

    [Op("modify.entity.erase", "Erase an entity", Writes = true)]
    static object Erase(Job job, string handle)
    {
        var entity = job.Edit<Entity>(handle);
        Try("", () => entity.Erase(), errorstatus => new { erased = false, errorstatus, handle });
        return new { erased = true, errorstatus = 0, handle };
    }

    [Op("modify.entity.xdata", "Set one application's extended data on an entity, replacing what that application had; empty values remove it", Writes = true)]
    static object XData(Job job, string handle, string appName,
        [Description("{code, value} pairs: 1000, 1003, 1005 text; 1010-1013 [x, y, z]; 1040-1042 number; 1070, 1071 whole number")] Datum[] values)
    {
        if (appName.Length == 0) throw new OpError("MISSING_ARG", "app_name is required");
        TypedValue[] data = [new(1001, appName), .. values.Select(Typed)];
        var entity = job.Edit<Entity>(handle);
        var apps = job.Open<RegAppTable>(job.Db.RegAppTableId);
        if (!apps.Has(appName) && values.Length == 0) return Report(true, 0);
        if (!apps.Has(appName)) Try("REGAPP_FAILED", () =>
        {
            var app = new RegAppTableRecord { Name = appName };
            apps.UpgradeOpen();
            apps.Add(app);
            job.Tr.AddNewlyCreatedDBObject(app, true);
        }, errorstatus => Report(false, errorstatus));
        Try("", () => entity.XData = new ResultBuffer(data), errorstatus => Report(false, errorstatus));
        return Report(true, 0);

        object Report(bool set, int errorstatus) => new { set, errorstatus, handle, app_name = appName, item_count = values.Length };
    }

    static TypedValue Typed(Datum datum, int index)
    {
        try
        {
            return datum.Code switch
            {
                1000 or 1003 => Of<string>(),
                1005 => Of<string>() is { Value: string handle } given && ulong.TryParse(handle, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out _) ? given : throw new FormatException("a handle in hexadecimal expected"),
                >= 1010 and <= 1013 => Of<Point3d>(),
                >= 1040 and <= 1042 => new(datum.Code.Value, Finite()),
                1070 => new(1070, checked((short)Whole())),
                1071 => new(1071, checked((int)Whole())),
                null => throw new FormatException("code is missing"),
                _ => throw new FormatException("this code cannot be set")
            };
        }
        catch (Exception e) when (e is JsonException or FormatException or OverflowException or InvalidOperationException)
        {
            throw new OpError("MALFORMED_XDATA_CODE", $"values[{index}] code {datum.Code}: {e.InnerException?.Message ?? e.Message}");
        }

        TypedValue Of<T>() => new(datum.Code!.Value, datum.Value.Deserialize<T>(Wire.Options));
        double Finite() =>
            datum.Value.ValueKind != JsonValueKind.Number ? datum.Value.Deserialize<double>(Wire.Options)
            : datum.Value.GetDouble() is var n && double.IsFinite(n) ? n : throw new FormatException("this number is out of range");
        double Whole() => datum.Value.Deserialize<double>(Wire.Options) is var n && double.IsInteger(n) ? n : throw new FormatException("whole number expected");
    }

    [Op("modify.entity.explode", "Put an entity's exploded pieces in model space; the entity stays", Writes = true, Settles = true)]
    static object Explode(Job job, string handle)
    {
        var source = job.Source<Entity>(handle);
        var pieces = new DBObjectCollection();
        Try("EXPLODE_FAILED", () => source.Explode(pieces));
        if (pieces.Cast<DBObject>().Any(piece => piece is Ole2Frame)) throw new OpError("OLE_DATA_LOST", $"AutoCAD explodes {handle} into OLE frames without their data");
        var handles = job.Place(pieces);
        return new { exploded = true, piece_count = handles.Length, handles, source = handle, modelspace_entities_after = job.ModelSpaceCount };
    }

    [Op("modify.entity.solid3d.boolean", "Unite, subtract or intersect a solid with another solid; the other solid stays", Writes = true)]
    static object Boolean(Job job, string handle, string otherHandle, [Description("unite, subtract or intersect")] string boolOp = "unite")
    {
        var operation = boolOp switch
        {
            "" or "unite" or "union" => BooleanOperationType.BoolUnite,
            "subtract" or "difference" => BooleanOperationType.BoolSubtract,
            "intersect" or "intersection" => BooleanOperationType.BoolIntersect,
            _ => throw new OpError("INVALID_ARGUMENT", "bool_op must be unite, subtract or intersect")
        };
        if (boolOp.Length == 0) boolOp = "unite";
        var solid = job.Edit<Solid3d>(handle, "INVALID_INPUT");
        if (job.TryId(otherHandle, out var id) && id == solid.ObjectId) throw new OpError("ENTITY_NOT_FOUND", "other_handle must name another solid");
        using var other = (Solid3d)job.Source<Solid3d>(otherHandle).Clone();
        Try("", () => solid.BooleanOperation(operation, other), errorstatus => Report(false, errorstatus));
        return Report(true, 0);

        object Report(bool modified, int errorstatus) => new { modified, errorstatus, handle, other_handle = otherHandle, bool_op = boolOp, empty = solid.IsNull };
    }
}
