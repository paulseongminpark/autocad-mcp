using System.ComponentModel;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using static AutocadMcp.Engine.Ops.Entities;

namespace AutocadMcp.Engine.Ops;

static class Marks
{
    [Op("write.entity.tolerance", "Create a feature control frame (TOLERANCE)", Writes = true)]
    static object Tolerance(Job job, Point3d location, [Description("Frame codes; %%v separates cells")] string text = "%%v", Vector3d? normal = null, Vector3d? direction = null, string layer = "")
    {
        Vector3d up = normal ?? Vector3d.ZAxis, along = direction ?? Vector3d.XAxis;
        if (up.CrossProduct(along).IsZeroLength()) throw new OpError("INVALID_ARGUMENT", "direction must not be zero or along normal");
        var frame = new FeatureControlFrame(text, location, up, along);
        var made = job.Create(frame, layer);
        frame.DimensionStyle = job.Db.Dimstyle;
        return made;
    }

    [Op("write.entity.shape", "Place a shape from a compiled shape file (.shx)", Writes = true)]
    static object Shape(Job job, Point3d position, [Description("Shape name in the file, such as CIRC1; give name or shape_number")] string name = "", int shapeNumber = 0,
        [Description("Shape file on AutoCAD's support path")] string file = "ltypeshp.shx", double size = 1, [Description("Radians")] double rotation = 0, double widthFactor = 1, string layer = "")
    {
        if (name.Length == 0 && shapeNumber == 0) throw new OpError("MISSING_ARG", "name or shape_number is required");
        var shape = new Shape(position, Positive(size, nameof(size)), rotation, widthFactor);
        var made = job.Create(shape, layer);
        shape.StyleId = ShapeFile(job, file);
        Try("SHAPE_NOT_FOUND", () =>
        {
            if (name.Length > 0) shape.Name = name;
            else shape.ShapeNumber = checked((short)shapeNumber);
        });
        if (shape.Name.Length == 0 || shapeNumber != 0 && shapeNumber != shape.ShapeNumber) throw new OpError("SHAPE_NOT_FOUND", $"{file} has no shape {name} with number {shapeNumber}");
        return ((Dictionary<string, object?>)made).With(new { name = shape.Name, shape_number = shape.ShapeNumber, file });
    }

    static ObjectId ShapeFile(Job job, string file)
    {
        var styles = job.Open<TextStyleTable>(job.Db.TextStyleTableId, true);
        var loaded = styles.Cast<ObjectId>().FirstOrDefault(id => job.Open<TextStyleTableRecord>(id) is { IsShapeFile: true } s && s.FileName.Equals(file, StringComparison.OrdinalIgnoreCase));
        if (!loaded.IsNull) return loaded;
        var style = new TextStyleTableRecord { IsShapeFile = true, FileName = file };
        var id = styles.Add(style);
        job.Tr.AddNewlyCreatedDBObject(style, true);
        return id;
    }
}
