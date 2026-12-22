using System.Reflection;
using System.Text.Json;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace AutocadMcp.Engine.Ops;

static class Probe
{
    [Op("write.entity.line", "Create a line", Writes = true)]
    static object Line(Job job, Point3d start, Point3d end, string layer = "") => job.Create(new Line(start, end), layer, new { start, end });

    [Op("write.entity.point", "Create a point", Writes = true)]
    static object Point(Job job, Point3d position, string layer = "") => job.Create(new DBPoint(position), layer);

    [Op("inspect.entity.common", "Common properties of one entity")]
    static object Common(Job job, string handle)
    {
        var e = job.Open<Entity>(handle);
        return Values.Common(e).With(new { lineweight = (int)e.LineWeight });
    }

    [Op("compute.geometry.point.distance", "Distance between two points")]
    static object Distance(Job job, Point3d a, Point3d b) => new { a, b, distance = a.DistanceTo(b) };

    [Op("write.dimstyle.create", "Create or update a dimension style", Writes = true)]
    static object DimStyle(Job job, string name = "AUTOCAD_MCP_DIMSTYLE", [Rest(typeof(DimStyleTableRecord), "Dim")] Dictionary<PropertyInfo, JsonElement>? vars = null)
    {
        var table = job.Open<DimStyleTable>(job.Db.DimStyleTableId, true);
        var created = !table.Has(name);
        DimStyleTableRecord style;
        if (created)
        {
            style = new DimStyleTableRecord { Name = name };
            table.Add(style);
            job.Tr.AddNewlyCreatedDBObject(style, true);
        }
        else style = job.Open<DimStyleTableRecord>(table[name], true);
        foreach (var (property, value) in vars!)
            property.SetValue(style, property.PropertyType == typeof(Color) ? Color.FromColorIndex(ColorMethod.ByAci, value.Deserialize<short>(Wire.Options)) : value.Deserialize(property.PropertyType, Wire.Options));
        return new { created, updated = !created, errorstatus = 0, name, resolution_error = "", dimstyles_after = table.Cast<ObjectId>().Count() };
    }
}
