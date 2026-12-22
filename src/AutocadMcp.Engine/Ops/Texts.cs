using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace AutocadMcp.Engine.Ops;

static class Texts
{
    [Op("write.entity.text", "Create single-line text", Writes = true)]
    static object Single(Job job, Point3d position, string text = "", double height = 2.5, string layer = "")
    {
        var entity = new DBText { Position = position, TextString = text };
        if (Annotations.Given(height, "height")) entity.Height = height;
        return job.Created(entity, layer);
    }

    [Op("write.entity.mtext", "Create multiline text (MTEXT)", Writes = true)]
    static object Multiline(Job job, Point3d position, string text = "", double height = 2.5, string layer = "")
    {
        var entity = new MText { Location = position };
        if (Annotations.Given(height, "height")) entity.TextHeight = height;
        entity.Contents = text;
        return job.Created(entity, layer);
    }
}
