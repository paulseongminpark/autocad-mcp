using System.ComponentModel;
using System.Text.Json;
using Autodesk.AutoCAD.DatabaseServices;

namespace AutocadMcp.Engine.Ops;

static class DynamicBlocks
{
    static readonly string[] Types = ["null", "real", "int32", "int16", "int8", "text", "bchunk", "handle", "hard_ownership_id", "soft_ownership_id", "hard_pointer_id", "soft_pointer_id", "point3d", "int64"];

    static string TypeName(short code) => code >= 0 && code < Types.Length ? Types[code] : "unrecognized";

    static object? Plain(object? value) => value is double or int or short or string or Autodesk.AutoCAD.Geometry.Point3d ? value : null;

    static object Describe(DynamicBlockReferenceProperty p) => new
    {
        name = p.PropertyName,
        type = TypeName(p.PropertyTypeCode),
        value = Plain(p.Value),
        read_only = p.ReadOnly,
        show = p.Show,
        visible_in_current_visibility_state = p.VisibleInCurrentVisibilityState,
        description = p.Description,
        units_type = p.UnitsType switch
        {
            DynamicBlockReferencePropertyUnitsType.NoUnits => "none",
            DynamicBlockReferencePropertyUnitsType.Angular => "angular",
            DynamicBlockReferencePropertyUnitsType.Distance => "distance",
            DynamicBlockReferencePropertyUnitsType.Area => "area",
            _ => "unknown"
        },
        allowed_values = p.GetAllowedValues().Select(Plain).ToArray()
    };

    static Dictionary<string, object?> Describe(Job job, BlockReference reference)
    {
        var inserted = job.Open<BlockTableRecord>(reference.BlockTableRecord).Name;
        var dynamic = reference.IsDynamicBlock;
        var name = dynamic && !reference.DynamicBlockTableRecord.IsNull ? job.Open<BlockTableRecord>(reference.DynamicBlockTableRecord).Name : inserted;
        object[] properties = [];
        if (dynamic)
        {
            using var found = reference.DynamicBlockReferencePropertyCollection;
            properties = [.. found.Cast<DynamicBlockReferenceProperty>().Select(Describe)];
        }
        return new()
        {
            ["handle"] = reference.Handle,
            ["block_name"] = name,
            ["insert_block_name"] = inserted,
            ["is_dynamic_block"] = dynamic,
            ["position"] = reference.Position,
            ["rotation"] = reference.Rotation,
            ["property_count"] = properties.Length,
            ["properties"] = properties
        };
    }

    static BlockReference Reference(Job job, string handle) =>
        job.Tr.GetObject(job.Id(handle, "HANDLE_NOT_FOUND"), OpenMode.ForRead) as BlockReference
        ?? throw new OpError("NOT_A_BLOCK_REFERENCE", $"{handle} is not a block reference");

    static BlockTableRecord Space(Job job, string blockHandle, string blockName)
    {
        if (blockHandle.Length > 0) return job.Open<BlockTableRecord>(blockHandle, missing: "BLOCK_NOT_FOUND");
        if (blockName.Length == 0) return job.ModelSpace();
        var blocks = job.Open<BlockTable>(job.Db.BlockTableId);
        return blocks.Has(blockName) ? job.Open<BlockTableRecord>(blocks[blockName]) : throw new OpError("BLOCK_NOT_FOUND", $"no block named '{blockName}'");
    }

    [Op("inspect.dynblock.references", "Block references of one block record (model space by default) with their dynamic properties")]
    static object References(Job job, bool dynamicOnly = true, string blockHandle = "", string blockName = "")
    {
        var space = Space(job, blockHandle, blockName);
        var kind = Autodesk.AutoCAD.Runtime.RXObject.GetClass(typeof(BlockReference));
        var all = space.Cast<ObjectId>().Where(id => id.ObjectClass.IsDerivedFrom(kind)).Select(id => job.Open<BlockReference>(id)).ToArray();
        var dynamic = all.Where(r => r.IsDynamicBlock).ToArray();
        return new
        {
            block_handle = space.ObjectId,
            block_reference_count = all.Length,
            dynamic_block_reference_count = dynamic.Length,
            dynamic_only = dynamicOnly,
            references = (dynamicOnly ? dynamic : all).Select(r => Describe(job, r)).ToArray()
        };
    }

    [Op("inspect.dynblock.properties", "Dynamic properties of one block reference")]
    static object Properties(Job job, string handle = "")
    {
        if (handle.Length == 0) throw new OpError("MISSING_HANDLE", "handle is required");
        return Describe(job, Reference(job, handle));
    }

    [Op("write.dynblock.property", "Set one dynamic property of one block reference", Writes = true)]
    static object Set(Job job, string handle = "", string propertyName = "", [Description("number or string, matching the property type")] JsonElement? value = null)
    {
        if (handle.Length == 0) throw new OpError("MISSING_HANDLE", "handle is required");
        if (propertyName.Length == 0) throw new OpError("MISSING_PROPERTY_NAME", "property_name is required");
        if (value is not { ValueKind: JsonValueKind.Number or JsonValueKind.String or JsonValueKind.True or JsonValueKind.False } given)
            throw new OpError("MISSING_VALUE", "value is required as a number or a string");
        var reference = Reference(job, handle);
        if (!reference.IsDynamicBlock) throw new OpError("NOT_A_DYNAMIC_BLOCK", $"block reference '{handle}' has no dynamic block properties");
        var constrained = Constrained(job, reference.DynamicBlockTableRecord);
        if (job.Host == "side_database" && constrained) throw new OpError(OpError.DocumentRequired, "a block with parametric constraints is re-evaluated only in an open document");
        job.Editable(reference.ObjectId);
        reference.UpgradeOpen();
        using var properties = reference.DynamicBlockReferencePropertyCollection;
        var target = properties.Cast<DynamicBlockReferenceProperty>().FirstOrDefault(p => p.PropertyName == propertyName)
            ?? throw new OpError("PROPERTY_NOT_FOUND", $"no dynamic property named '{propertyName}' on '{handle}'");
        if (target.ReadOnly) throw new OpError("PROPERTY_READ_ONLY", $"dynamic property '{propertyName}' is read-only");
        var type = TypeName(target.PropertyTypeCode);
        var wanted = Typed(type, given) ?? throw new OpError("UNSUPPORTED_PROPERTY_TYPE",
            $"'{propertyName}' is {type}; give a number that fits for real, int16 and int32, or a string for text");
        var allowed = target.GetAllowedValues();
        if (allowed.Length > 0 && !allowed.Contains(wanted))
            throw new OpError("VALUE_NOT_ALLOWED", $"'{propertyName}' allows {string.Join(", ", allowed)}");
        var boxBefore = Box(reference);
        var before = target.Value;
        target.Value = wanted;
        if (constrained) AssocNetworks.Evaluate(job);
        var after = target.Value;
        var anonymous = reference.AnonymousBlockTableRecord;
        return new
        {
            handle = reference.Handle,
            property_name = propertyName,
            property_type = type,
            requested_value = wanted,
            value_before = Plain(before),
            value_after = Plain(after),
            changed = !Equals(before, after),
            bbox_before = boxBefore,
            bbox_after = Box(reference),
            anonymous_block_handle = anonymous.IsNull ? null : (object)anonymous,
            staged_rolled_back = false,
            errorstatus = 0
        };
    }

    static bool Constrained(Job job, ObjectId definition) =>
        job.Open<BlockTableRecord>(definition).ExtensionDictionary is { IsNull: false } extension && job.Open<DBDictionary>(extension).Contains("ACAD_ASSOCNETWORK");

    static object? Typed(string type, JsonElement given)
    {
        if (type == "text") return given.ValueKind == JsonValueKind.String ? given.GetString() : null;
        if (given.ValueKind == JsonValueKind.String) return null;
        var number = given.ValueKind == JsonValueKind.Number ? given.GetDouble() : given.GetBoolean() ? 1 : 0;
        return type switch
        {
            "real" => number,
            "int32" when number == (int)number => (int)number,
            "int16" when number == (short)number => (short)number,
            _ => null
        };
    }

    static double[]? Box(Entity entity)
    {
        try
        {
            var box = EntityExtents.Exact(entity);
            return [box.MinPoint.X, box.MinPoint.Y, box.MinPoint.Z, box.MaxPoint.X, box.MaxPoint.Y, box.MaxPoint.Z];
        }
        catch (Autodesk.AutoCAD.Runtime.Exception) { return null; }
    }
}
