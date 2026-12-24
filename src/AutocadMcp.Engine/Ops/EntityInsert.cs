using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.DatabaseServices.Filters;
using Autodesk.AutoCAD.Geometry;
using static AutocadMcp.Engine.Ops.ObjectReading;

namespace AutocadMcp.Engine.Ops;

public sealed partial class EntityWriter
{
    void Insert(BlockReference x, bool clipped)
    {
        var name = Block(x.BlockTableRecord);
        var isDynamic = x.IsDynamicBlock;
        whole &= name is not null;
        w.Put("position", x.Position).Put("scale", x.ScaleFactors.ToArray()).Put("rotation", x.Rotation).Put("normal", x.Normal);
        Matrix("definition_to_owner_transform", x.BlockTransform);
        w.Put("transform_convention", "row_major; q=M@[x,y,z,1]; definition_to_immediate_owner; btr_origin_included_once")
            .Put("block_name", name ?? "").Put("effective_name", (isDynamic ? Block(x.DynamicBlockTableRecord) : name) ?? name ?? "").Put("block_record_handle", x.BlockTableRecord);
        using (w.List("attributes"))
            foreach (var id in x.Attributes)
            {
                using var a = Need<AttributeReference>(id);
                if (a is not null)
                    using (w.Object()) w.Put("handle", id).Put("tag", a.Tag).Put("value", a.TextString).Put("position", a.Position).Put("height", a.Height).Put("rotation", a.Rotation);
            }

        var grid = x as MInsertBlock;
        using (w.Object("instance_semantics"))
        {
            w.Put("mode", grid is not null ? "MINSERT" : isDynamic ? "DYNAMIC" : x.Annotative == AnnotativeStates.True ? "ANNOTATIVE" : x.GetRXClass().Name == "AcDbBlockReference" ? "STATIC_SINGLE" : "OTHER")
                .Put("row_count", grid?.Rows ?? 1).Put("column_count", grid?.Columns ?? 1).Put("row_spacing", grid?.RowSpacing ?? 0).Put("column_spacing", grid?.ColumnSpacing ?? 0)
                .Put("xclip", clipped ? "PRESENT" : "NONE");
            if (isDynamic) w.Put("dynamic_evaluated_btr_handle", x.AnonymousBlockTableRecord.IsNull ? x.BlockTableRecord : x.AnonymousBlockTableRecord);
            else w.WriteNull("dynamic_evaluated_btr_handle");
            w.WriteNull("xref_source_sha256");
        }
    }

    void Matrix(string name, Matrix3d matrix)
    {
        var cells = matrix.ToArray();
        if (cells.All(double.IsFinite)) w.Put(name, cells); else w.WriteNull(name);
    }

    bool Clip(Entity e)
    {
        w.Put("extension_dictionary_handle", e.ExtensionDictionary);
        Extensions.Add((e.Handle, e.ExtensionDictionary));
        using var extension = Need<DBDictionary>(e.ExtensionDictionary);
        if (extension is null || !extension.Contains("ACAD_FILTER")) return false;
        using var filters = Need<DBDictionary>(extension.GetAt("ACAD_FILTER"));
        if (filters is null || !filters.Contains("SPATIAL")) return false;
        using var filter = filters.GetAt("SPATIAL").ReadClip();
        if (filter is null || !Ask(() => filter.Definition, out var clip)) return whole = false;

        var toBlock = filter.OriginalInverseBlockTransform;
        var toWorld = filter.ClipSpaceToWorldCoordinateSystemTransform;
        var points = clip.GetPoints().Cast<Point2d>().ToArray();
        var ring = clip.Ring();
        using (w.Object("xclip"))
            w.Put("enabled", clip.Enabled).Put("inverted", filter.Inverted).Put("elevation", clip.Elevation)
                .Put("front_clip", clip.FrontClip).Put("back_clip", clip.BackClip).Put("normal", clip.Normal)
                .Put("boundary", points.Length, i => points[i])
                .Put("boundary_block", ring.Length, i => Moved(ring[i], toBlock) is var p ? new Point2d(p.X, p.Y) : default)
                .Put("boundary_wcs", points.Length, i => Moved(points[i], toWorld))
                .Put("inv_block_xform", toBlock.ToArray());
        return true;

        static Point3d Moved(Point2d p, Matrix3d by) => new Point3d(p.X, p.Y, 0).TransformBy(by);
    }
}

static class ClipShape
{
    extension(SpatialFilterDefinition shape)
    {
        public Point2d[] Ring() => shape.GetPoints().Cast<Point2d>().ToArray() is var points && points is [var a, var c] ? [a, new(c.X, a.Y), c, new(a.X, c.Y)] : points;
    }
}
