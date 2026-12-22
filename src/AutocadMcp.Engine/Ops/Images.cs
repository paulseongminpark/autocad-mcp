using System.Collections;
using System.ComponentModel;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using static AutocadMcp.Engine.Ops.Entities;

namespace AutocadMcp.Engine.Ops;

static class Images
{
    [Op("write.entity.wipeout", "Create a wipeout (a blank area that hides what lies under it)", Writes = true)]
    static object Wipeout(Job job, [Also("points")] Point3d[] vertices, string layer = "")
    {
        if (vertices.Length < 3) throw new OpError("MISSING_ARG", "vertices needs at least 3 points");
        var elevation = Level(vertices.Select(v => v.Z));
        Point2dCollection outline = [.. vertices.Select(v => new Point2d(v.X, v.Y))];
        if (outline[^1] != outline[0]) outline.Add(outline[0]);
        LoadImageModule();
        var wipeout = new Wipeout();
        Try("WIPEOUT_CLIP_FAILED", () => wipeout.SetFrom(outline, Vector3d.ZAxis));
        wipeout.TransformBy(Matrix3d.Displacement(new Vector3d(0, 0, elevation)));
        return job.Create(wipeout, layer, new { kind = "AcDbWipeout" });
    }

    [Op("write.entity.rasterimage", "Attach an image file and place it", Writes = true)]
    static object RasterImage(Job job, [Description("Full path of the image file")] string imagePath, [Description("Lower left corner")] Point3d position, double width = 1, double height = 1,
        [Description("Name of the image in the drawing; the file name when omitted")] string name = "", string layer = "")
    {
        if (imagePath.Length == 0) throw new OpError("MISSING_ARG", "image_path is required");
        LoadImageModule();
        var definition = Definition(job, imagePath, name);
        var image = new RasterImage { ImageDefId = definition.ObjectId, Orientation = new CoordinateSystem3d(position, new Vector3d(Positive(width, nameof(width)), 0, 0), new Vector3d(0, Positive(height, nameof(height)), 0)) };
        image.SetClipBoundaryToWholeImage();
        var made = job.Create(image, layer, new { kind = "AcDbRasterImage" });
        Autodesk.AutoCAD.DatabaseServices.RasterImage.EnableReactors(true);
        image.AssociateRasterDef(definition);
        return made;
    }

    static RasterImageDef Definition(Job job, string path, string name)
    {
        var owner = RasterImageDef.GetImageDictionary(job.Db);
        var images = job.Open<DBDictionary>(owner.IsNull ? RasterImageDef.CreateImageDictionary(job.Db) : owner, true);
        var known = name.Length == 0 ? images.Cast<DictionaryEntry>().Select(e => Open((ObjectId)e.Value!)).FirstOrDefault(Same) : images.Contains(name) ? Open(images.GetAt(name)) : null;
        if (known is not null) return Same(known) ? known : throw new OpError("IMAGE_DEF_FAILED", $"'{name}' already names {known.SourceFileName}");
        var definition = new RasterImageDef();
        Try("IMAGE_DEF_FAILED", () =>
        {
            definition.SourceFileName = path;
            definition.Load();
        });
        images.SetAt(name.Length > 0 ? name : RasterImageDef.SuggestName(images, path), definition);
        job.Tr.AddNewlyCreatedDBObject(definition, true);
        return definition;

        RasterImageDef Open(ObjectId id) => job.Open<RasterImageDef>(id, true);
        bool Same(RasterImageDef d) => d.SourceFileName.Equals(path.Replace('/', '\\'), StringComparison.OrdinalIgnoreCase);
    }

    static void LoadImageModule() => SystemObjects.DynamicLinker.LoadModule("acismobj26.dbx", false, false);
}
