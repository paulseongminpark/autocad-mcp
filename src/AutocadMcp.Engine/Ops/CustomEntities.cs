using System.ComponentModel;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.GraphicsInterface;

namespace AutocadMcp.Engine.Ops;

static class CustomEntities
{
    [Op("extend.customclass.create", "Create a probe: a custom entity with a center and a size", Writes = true)]
    static object Create(Job job, Point3d? center = null, [Also("x")] double cx = 0, [Also("y")] double cy = 0, [Also("z")] double cz = 0, double size = 1)
    {
        var at = center ?? new(cx, cy, cz);
        var handle = job.Append(CustomObjects.CreateProbe(at, size));
        return new { created = true, errorstatus = 0, handle, center = at, size, autocad_mcp_probes_after = CustomObjects.Count(job) };
    }

    [Op("inspect.customclass.count", "Count the probes in model space")]
    static object Count(Job job) => new { autocad_mcp_probes = CustomObjects.Count(job), modelspace_entities = job.ModelSpaceCount };

    static object Trial(Job job, Point3d center, double size, Func<Job, Entity, object> use)
    {
        using var tr = job.Db.TransactionManager.StartTransaction();
        var trial = new Job(job.Db, tr, job.Host);
        var probe = CustomObjects.CreateProbe(center, size);
        trial.Append(probe);
        return use(trial, probe);
    }

    static int Status(Action call)
    {
        try { call(); return 0; }
        catch (Autodesk.AutoCAD.Runtime.Exception e) { return (int)e.ErrorStatus; }
    }

    static Point3d Center(Entity probe) => CustomObjects.ReadProbe(probe).Center;

    [Op("extend.customentity.db_defaults", "Layer and linetype a new probe gets from the drawing")]
    static object Defaults(Job job) => Trial(job, default, 1, (_, probe) => new { appended = true, errorstatus = 0, layer = probe.Layer, linetype = probe.Linetype });

    [Op("extend.customentity.list", "Properties of a trial probe")]
    static object List(Job job, double size = 3) => Trial(job, new(12, 34, 0), size, (_, probe) =>
    {
        var read = CustomObjects.ReadProbe(probe);
        return Values.Common(probe).With(new { is_autocad_mcpprobe = CustomObjects.IsProbe(probe), probe_center = read.Center, probe_size = read.Size });
    });

    [Op("extend.customentity.geom_extents", "Extents of a trial probe")]
    static object Extents(Job job, double size = 5) => Trial(job, new(10, 20, 0), size, (_, probe) =>
    {
        var extents = probe.GeometricExtents;
        return new { appended = true, size, has_extents = true, min = extents.MinPoint, max = extents.MaxPoint };
    });

    [Op("extend.customentity.transform", "Scale, rotate and move a trial probe; moves it by 100,0,0 when nothing is given")]
    static object Transform(Job job, Vector3d? translate = null, double? scale = null, [Description("Radians around z")] double? rotate = null, [Description("Center of scale and rotate")] Point3d pivot = default) => Trial(job, default, 2, (_, probe) =>
    {
        if (translate is null && scale is null && rotate is null) translate = new(100, 0, 0);
        var before = probe.GeometricExtents.MinPoint;
        probe.TransformBy(Matrix3d.Displacement(translate ?? default) * Matrix3d.Rotation(rotate ?? 0, Vector3d.ZAxis, pivot) * Matrix3d.Scaling(scale ?? 1, pivot));
        return new { appended = true, transform_status = 0, extents_moved = before.DistanceTo(probe.GeometricExtents.MinPoint) > 1e-9 };
    });

    [Op("extend.customentity.grips", "Read the grips of a trial probe and drag one")]
    static object Grips(Job job) => Trial(job, default, 3, (_, probe) =>
    {
        var points = new Point3dCollection();
        probe.GetGripPoints(points, [], []);
        probe.MoveGripPointsAt([0], new(2, 0, 0));
        return new { get_status = 0, move_status = 0, grip_count = points.Count, moved_by_grip = Center(probe) == new Point3d(2, 0, 0) };
    });

    [Op("extend.customentity.stretch", "Read the stretch points of a trial probe and drag one")]
    static object Stretch(Job job) => Trial(job, default, 3, (_, probe) =>
    {
        var points = new Point3dCollection();
        probe.GetStretchPoints(points);
        probe.MoveStretchPointsAt([0], new(0, 3, 0));
        return new { get_status = 0, move_status = 0, stretch_point_count = points.Count, moved_by_stretch = Center(probe) == new Point3d(0, 3, 0) };
    });

    [Op("extend.customentity.osnap", "Center snap of a trial probe")]
    static object Snap(Job job) => Trial(job, new(10, 20, 0), 4, (_, probe) =>
    {
        var points = new Point3dCollection();
        probe.GetObjectSnapPoints(ObjectSnapModes.ModeCenter, 0, new(10, 20, 0), Point3d.Origin, Matrix3d.Identity, points, []);
        return new { osnap_status = 0, snap_count = points.Count, first_snap = points[0] };
    });

    [Op("extend.customentity.explode", "What AutoCAD answers when a trial probe is exploded")]
    static object Explode(Job job) => Trial(job, default, 6, (_, probe) =>
    {
        using var pieces = new DBObjectCollection();
        return new { appended = true, explode_status = Status(() => probe.Explode(pieces)), piece_count = pieces.Count, note = "AutocadMcpProbe has no explode override; base protocol status reported honestly" };
    });

    [Op("extend.customentity.intersect", "What AutoCAD answers when a trial probe is intersected with a line")]
    static object Intersect(Job job) => Trial(job, default, 10, (trial, probe) =>
    {
        var line = new Line(new(-20, 0, 0), new(20, 0, 0));
        trial.Append(line);
        var points = new Point3dCollection();
        return new { probe_appended = true, line_appended = true, intersect_status = Status(() => probe.IntersectWith(line, Autodesk.AutoCAD.DatabaseServices.Intersect.OnBothOperands, points, 0, 0)), point_count = points.Count, points };
    });

    [Op("extend.customentity.subentpaths", "What AutoCAD answers when a trial probe is asked for its faces")]
    static object Subentities(Job job) => Trial(job, default, 4, (_, probe) =>
    {
        FullSubentityPath[] paths = [];
        return new { appended = true, subentpaths_status = Status(() => paths = probe.GetSubentityPathsAtGraphicsMarker(SubentityType.Face, 0, Point3d.Origin, Matrix3d.Identity, [])), path_count = paths.Length, note = "hostless null-marker probe (custom entity has no subentity protocol)" };
    });

    [Op("extend.customentity.draw_world", "Draw a trial probe without a viewport and count its circles")]
    static object DrawWorld(Job job) => Trial(job, default, 5, (_, probe) =>
    {
        var returned = World(job, probe, out var circles);
        return new { appended = true, is_autocad_mcpprobe = CustomObjects.IsProbe(probe), world_draw_returned = returned, circle_primitives = circles, embedded_acdbcircle_forwarded = circles > 0 };
    });

    [Op("extend.customobject.embedded", "Check that a trial probe draws through the circle inside it")]
    static object Embedded(Job job) => Trial(job, new(1, 2, 0), 2.5, (_, probe) =>
    {
        World(job, probe, out var circles);
        return new { container_class = probe.GetRXClass().Name, embedded_entity_class = "AcDbCircle", forwarded_worlddraw = circles > 0, circle_primitives = circles };
    });

    static bool World(Job job, Entity probe, out int circles)
    {
        var drawn = new Drawn();
        using var recorder = new WorldRecorder(job.Db, RegenType.StandardDisplay, drawn);
        var returned = probe.WorldDraw(recorder);
        circles = drawn.Primitives["circle"];
        return returned;
    }

    [Op("extend.customentity.draw_viewport", "Draw a trial probe through a viewport and count its polylines")]
    static object DrawViewport(Job job) => Trial(job, default, 5, (_, probe) =>
    {
        var drawn = new Drawn();
        using var recorder = new ViewportRecorder(job.Db, RegenType.StandardDisplay, drawn);
        probe.ViewportDraw(recorder);
        return new { appended = true, is_autocad_mcpprobe = CustomObjects.IsProbe(probe), viewport_polyline_primitives = drawn.Primitives["polyline"], vertex_total = drawn.Vertices };
    });
}
