using System.ComponentModel;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace AutocadMcp.Engine.Ops;

static class Sections
{
    [Op("inspect.section.objects", "List the section objects in model space")]
    static object List(Job job)
    {
        var kind = Autodesk.AutoCAD.Runtime.RXObject.GetClass(typeof(Section));
        var sections = job.ModelSpace().Cast<ObjectId>().Where(id => id.ObjectClass.IsDerivedFrom(kind)).Select(id => Describe(job.Open<Section>(id))).ToArray();
        return new { count = sections.Length, scope = "model_space", sections };
    }

    static object Describe(Section section)
    {
        var points = new Point3dCollection();
        section.GetVertices(points);
        var settings = section.Settings;
        return new
        {
            handle = section.Handle,
            name = section.Name,
            state = section.State switch { SectionState.Plane => "plane", SectionState.Boundary => "boundary", SectionState.Volume => "volume", _ => "unknown" },
            is_slice = section.IsSlice,
            num_vertices = points.Count,
            vertices = points.Cast<Point3d>().Select(p => Xyz(p.X, p.Y, p.Z)).ToArray(),
            elevation = section.Elevation,
            top_plane = section.TopPlane,
            bottom_plane = section.BottomPlane,
            height_above = section.Height(SectionHeight.HeightAboveSectionLine),
            height_below = section.Height(SectionHeight.HeightBelowSectionLine),
            normal = Xyz(section.Normal.X, section.Normal.Y, section.Normal.Z),
            vertical_direction = Xyz(section.VerticalDirection.X, section.VerticalDirection.Y, section.VerticalDirection.Z),
            viewing_direction = Xyz(section.ViewingDirection.X, section.ViewingDirection.Y, section.ViewingDirection.Z),
            has_jogs = section.HasJogs,
            thickness_depth = section.ThicknessDepth,
            section_plane_offset = section.SectionPlaneOffset,
            indicator_transparency = section.IndicatorTransparency,
            live_section_enabled = section.IsLiveSectionEnabled,
            settings = new { present = !settings.IsNull, handle = settings }
        };
    }

    static object Xyz(double x, double y, double z) => new { x, y, z };

    [Op("write.entity.section", "Create a section plane, boundary or volume", Writes = true)]
    static object Create(Job job, [Also("vertices")] Point3d[] points, string name = "", [Description("plane, boundary or volume")] string state = "", Vector3d? verticalDir = null, Vector3d? viewingDir = null, string layer = "")
    {
        if (points.Length < 2) throw new OpError("MISSING_ARG", "points needs at least 2 points");
        SectionState? wanted = state switch
        {
            "" => null,
            "plane" => SectionState.Plane,
            "boundary" => SectionState.Boundary,
            "volume" => SectionState.Volume,
            _ => throw new OpError("INVALID_ARGUMENT", "state must be plane, boundary or volume")
        };
        var line = new Point3dCollection(points);
        var up = verticalDir ?? Vector3d.ZAxis;
        var section = (viewingDir is { } view ? new Section(line, up, view) : new Section(line, up)).Filled(made =>
        {
            if (name.Length > 0) Annotations.Must("INVALID_ARG", () => made.Name = name);
            if (wanted is { } s) made.State = s;
        });
        return job.Created(section, layer, new { name, state = state.Length > 0 ? state : "plane", num_vertices = points.Length });
    }

    [Op("write.section.generate2d", "Measure the section geometry of a throwaway box cut at its middle; the drawing does not change")]
    static object Generate(Job job, double xLen = 100, double yLen = 100, double zLen = 100)
    {
        using var box = new Solid3d();
        Annotations.Must("CREATE_BOX_FAILED", () => box.CreateBox(xLen, yLen, zLen));
        using var section = new Section(new Point3dCollection([new(0, -(yLen + 100), 0), new(0, yLen + 100, 0)]), Vector3d.ZAxis);
        Array boundary = null!, fill = null!, background = null!, foreground = null!, tangency = null!;
        Annotations.Must("GENERATE_FAILED", () => section.GenerateSectionGeometry(box, out boundary, out fill, out background, out foreground, out tangency));
        var report = new
        {
            generated = true,
            intersection_boundary_count = boundary.Length,
            intersection_fill_count = fill.Length,
            background_count = background.Length,
            foreground_count = foreground.Length,
            curve_tangency_count = tangency.Length
        };
        foreach (var part in new[] { boundary, fill, background, foreground, tangency }.SelectMany(a => a.OfType<IDisposable>())) part.Dispose();
        return report;
    }
}
