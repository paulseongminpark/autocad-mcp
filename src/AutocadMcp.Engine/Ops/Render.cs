using System.ComponentModel;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.GraphicsInterface;

namespace AutocadMcp.Engine.Ops;

static class Render
{
    const string RegenHelp = "How the entity is asked to draw itself: standard, shaded, hide_or_shade, explode or proxy";

    static RegenType Regen(string name) => name switch
    {
        "standard" or "standard_display" => RegenType.StandardDisplay,
        "shaded" or "shaded_display" => RegenType.ShadedDisplay,
        "hide_or_shade" => RegenType.HideOrShadeCommand,
        "explode" or "for_explode" => RegenType.ForExplode,
        "proxy" or "save_world_draw_for_proxy" => RegenType.SaveWorldDrawForProxy,
        _ => throw new OpError("INVALID_ARGUMENT", $"regen_type {name} is not one of standard, shaded, hide_or_shade, explode, proxy")
    };

    static Dictionary<string, object?> Report(Entity e, string handle, bool world, Drawn drawn)
    {
        var report = new Dictionary<string, object?>
        {
            ["handle"] = handle,
            ["entity_class"] = e.GetRXClass().Name,
            ["world_draw_returned"] = world,
            ["primitive_total"] = drawn.Total,
            ["vertex_total"] = drawn.Vertices,
            ["primitives"] = drawn.Primitives
        };
        if (drawn.First is { } first) report["first_vertex"] = first;
        if (drawn.Extents is { } x) report["extents"] = new { min = x.MinPoint, max = x.MaxPoint };
        return report;
    }

    static Dictionary<string, object?> World(Job job, string handle, string regen, out Drawn drawn)
    {
        var e = job.Open<Entity>(handle);
        using var recorder = new WorldRecorder(job.Db, Regen(regen), drawn = new());
        return Report(e, handle, e.WorldDraw(recorder), drawn);
    }

    [Op("render.draw.worldgeom", "Count the primitives an entity draws, without a viewport")]
    static object WorldGeometry(Job job, string handle, [Description(RegenHelp)] string regenType = "standard") => World(job, handle, regenType, out _);

    [Op("render.entity.worlddraw_override", "Count the primitives an entity's own worldDraw emits")]
    static object WorldDraw(Job job, string handle, [Description(RegenHelp)] string regenType = "standard") => World(job, handle, regenType, out _);

    [Op("render.polyline.helper", "Count the polylines an entity draws")]
    static object Polylines(Job job, string handle, [Description(RegenHelp)] string regenType = "standard") =>
        World(job, handle, regenType, out var drawn).With(new { polyline_calls = drawn.Primitives["polyline"] + drawn.Primitives["poly_polyline"] });

    [Op("render.facedata.attach", "Count the shells and meshes an entity draws with per-face data")]
    static object Faces(Job job, string handle, [Description(RegenHelp)] string regenType = "standard") =>
        World(job, handle, regenType, out var drawn).With(new { face_data_bearing_surfaces = drawn.FacedSurfaces });

    [Op("render.draw.viewportgeom", "Count the primitives an entity draws, through a top viewport when it needs one")]
    static object ViewportGeometry(Job job, string handle, [Description(RegenHelp)] string regenType = "standard")
    {
        var e = job.Open<Entity>(handle);
        var drawn = new Drawn();
        using var world = new WorldRecorder(job.Db, Regen(regenType), drawn);
        var done = e.WorldDraw(world);
        if (!done)
        {
            using var viewport = new ViewportRecorder(job.Db, Regen(regenType), drawn);
            e.ViewportDraw(viewport);
        }
        return Report(e, handle, done, drawn).With(new { viewport_draw_called = !done });
    }

    [Op("render.traits.set", "Color, lineweight, fill and linetype scale an entity sets while drawing itself")]
    static object Traits(Job job, string handle, [Description(RegenHelp)] string regenType = "standard")
    {
        var e = job.Open<Entity>(handle);
        using var recorder = new WorldRecorder(job.Db, Regen(regenType), new());
        e.WorldDraw(recorder);
        var t = recorder.Traits;
        return new
        {
            handle,
            color_set = t.Given.Contains(nameof(t.Color)),
            color = (int)t.Color,
            true_color_set = t.Given.Contains(nameof(t.TrueColor)),
            lineweight_set = t.Given.Contains(nameof(t.LineWeight)),
            lineweight = (int)t.LineWeight,
            linetype_scale = t.LineTypeScale,
            thickness = t.Thickness,
            fill_type = (int)t.FillType
        };
    }

    [Op("render.drawable.def", "Drawable kind of an entity")]
    static object Definition(Job job, string handle)
    {
        var e = job.Open<Entity>(handle);
        return new
        {
            handle,
            entity_class = e.GetRXClass().Name,
            is_persistent = e.IsPersistent,
            id_resolves_to_self = e.Id == e.ObjectId,
            drawable_type = (int)e.DrawableType,
            is_geometry_drawable = e.DrawableType == DrawableType.Geometry
        };
    }

    [Op("render.context.query", "Settings the drawing recorder hands to an entity")]
    static object Context(Job job, [Description(RegenHelp)] string regenType = "standard")
    {
        using var recorder = new WorldRecorder(job.Db, Regen(regenType), new());
        var context = recorder.Context;
        return new
        {
            regen_type = (int)recorder.RegenType,
            is_standard_display = recorder.RegenType == RegenType.StandardDisplay,
            number_of_isolines = recorder.NumberOfIsolines,
            is_dragging = recorder.IsDragging,
            regen_abort = recorder.RegenAbort,
            context_present = context is not null,
            context_database_bound = context?.Database == job.Db,
            is_plot_generation = context?.IsPlotGeneration == true
        };
    }

    [Op("inspect.entity.grips", "Grip points of an entity")]
    static object Grips(Job job, string handle)
    {
        var e = job.Open<Entity>(handle);
        using var points = new Point3dCollection();
        var status = 0;
        try { e.GetGripPoints(points, [], []); }
        catch (Autodesk.AutoCAD.Runtime.Exception x) { status = (int)x.ErrorStatus; }
        return new { handle, entity_class = e.GetRXClass().Name, grip_status = status, grip_count = points.Count, grips = points.Cast<Point3d>().ToArray() };
    }
}
