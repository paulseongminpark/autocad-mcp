using System.ComponentModel;
using System.Text.Json.Serialization;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace AutocadMcp.Engine.Ops;

static class Blocks
{
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    sealed record Filling(string? Tag, string Value = "", Point3d? Position = null, double? Height = null);

    [Op("write.entity.attribdef", "Create an attribute definition in model space, or inside a block definition", Writes = true)]
    static object AttributeDefinition(Job job, Point3d position, string tag = "", [Description("Default value")] string text = "", string prompt = "", double height = 1,
        bool constant = false, bool invisible = false, bool verifiable = false, bool preset = false, [Description("Block definition that receives it")] string block = "", string layer = "")
    {
        var home = block.Length > 0 ? job.Open<BlockTableRecord>(Definition(job, block), true) : null;
        var definition = new AttributeDefinition
        {
            Position = position, Height = Entities.Positive(height, nameof(height)), TextString = text, Tag = tag, Prompt = prompt,
            Constant = constant, Invisible = invisible, Verifiable = verifiable, Preset = preset
        };
        if (home is null) return job.Create(definition, layer);
        return new { created = true, errorstatus = 0, handle = job.Append(definition, layer, home), block, layer };
    }

    [Op("write.entity.attribute", "Add an attribute to a block reference", Writes = true)]
    static object Attribute(Job job, [Also("handle")] string blockrefHandle, Point3d position, string text = "VALUE", string tag = "AUTOCAD_MCP", double height = 1, string layer = "")
    {
        var owner = job.Edit<BlockReference>(blockrefHandle, "BLOCKREF_NOT_FOUND", "BLOCKREF_OPEN_FAILED");
        var attribute = new AttributeReference(position, text, tag, job.Db.Textstyle) { Height = Entities.Positive(height, nameof(height)) };
        if (layer.Length > 0) attribute.LayerId = job.Layer(layer);
        return new { created = true, errorstatus = 0, handle = Attach(job, owner, attribute), owner_blockref = blockrefHandle, tag, layer, modelspace_entities_after = job.ModelSpaceCount };
    }

    [Op("write.entity.blockref", "Insert a block", Writes = true)]
    static object BlockReference(Job job, [Description("Block definition")] string name, Point3d position, Vector3d? scale = null, [Description("Radians")] double rotation = 0,
        [Description("Attribute values {tag, value, position, height}; the block must define each tag")] Filling[]? attributes = null, string layer = "") =>
        Insert(job, name, new BlockReference(position, Definition(job, name)), scale, rotation, attributes, layer);

    [Op("write.entity.minsert", "Insert a block as a grid of columns and rows", Writes = true)]
    static object MInsert(Job job, [Description("Block definition")] string name, Point3d position, int columns = 1, int rows = 1, double colSpacing = 1, double rowSpacing = 1,
        Vector3d? scale = null, [Description("Radians")] double rotation = 0, [Description("Attribute values {tag, value, position, height}; the block must define each tag")] Filling[]? attributes = null, string layer = "")
    {
        if (columns is < 1 or > short.MaxValue || rows is < 1 or > short.MaxValue) throw new OpError("INVALID_ARGUMENT", "columns and rows must be from 1 to 32767");
        return Insert(job, name, new MInsertBlock(position, Definition(job, name), (short)columns, (short)rows, colSpacing, rowSpacing), scale, rotation, attributes, layer);
    }

    static ObjectId Definition(Job job, string name)
    {
        var blocks = job.Open<BlockTable>(job.Db.BlockTableId);
        return name.Length == 0 ? throw new OpError("MISSING_ARG", "name is required") : blocks.Has(name) ? blocks[name] : throw new OpError("BLOCK_NOT_FOUND", $"no block definition named '{name}'");
    }

    static object Insert(Job job, string block, BlockReference reference, Vector3d? scale, double rotation, Filling[]? attributes, string layer)
    {
        if (scale is { } s) reference.ScaleFactors = s.X != 0 && s.Y != 0 && s.Z != 0 ? new Scale3d(s.X, s.Y, s.Z) : throw new OpError("INVALID_ARGUMENT", "scale must not hold 0");
        reference.Rotation = rotation;
        var definitions = job.Open<BlockTableRecord>(reference.BlockTableRecord).Cast<ObjectId>().Where(id => id.ObjectClass.Name == "AcDbAttributeDefinition").Select(id => job.Open<AttributeDefinition>(id)).ToArray();
        var fills = (attributes ?? []).SelectMany(a => Matching(a, definitions).Select(d => (Fill: a, Definition: d))).ToArray();
        var made = job.Create(reference, layer, new { block, attributes_created = fills.Length });
        foreach (var (fill, definition) in fills)
        {
            var attribute = new AttributeReference();
            attribute.SetAttributeFromBlock(definition, reference.BlockTransform);
            if (fill.Position is { } position) attribute.Position = position;
            if (fill.Height is { } height) attribute.Height = Entities.Positive(height, "attribute height");
            attribute.TextString = fill.Value;
            Attach(job, reference, attribute);
        }
        return made;
    }

    static AttributeDefinition[] Matching(Filling fill, AttributeDefinition[] definitions)
    {
        if (string.IsNullOrEmpty(fill.Tag)) throw new OpError("INVALID_ARGUMENT", "every attribute needs a tag");
        AttributeDefinition[] found = [.. definitions.Where(d => d.Tag == fill.Tag)];
        if (found.Length == 0) throw new OpError("ATTRIBUTE_NOT_FOUND", $"the block defines no attribute '{fill.Tag}'; it defines {string.Join(", ", definitions.Select(d => d.Tag))}");
        if (found.Any(d => d.Constant)) throw new OpError("INVALID_ARGUMENT", $"attribute '{fill.Tag}' is constant; its value belongs to the block definition");
        return found;
    }

    static ObjectId Attach(Job job, BlockReference owner, AttributeReference attribute)
    {
        var id = owner.AttributeCollection.AppendAttribute(attribute);
        job.Tr.AddNewlyCreatedDBObject(attribute, true);
        return id;
    }
}
