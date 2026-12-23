using Autodesk.AutoCAD.BoundaryRepresentation;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Entity = Autodesk.AutoCAD.DatabaseServices.Entity;

namespace AutocadMcp.Engine.Ops;

static class BrepRead
{
    public static Brep Bind(Job job, string handle)
    {
        var entity = job.Find<Entity>(handle, "BREP_BIND_FAILED");
        var (brep, status) = Reading.Get(() => new Brep(entity));
        return status == 0 ? brep! : throw new OpError("BREP_BIND_FAILED", $"no boundary representation for {entity.GetRXClass().Name} (AcBr status {status})");
    }

    static object With<T>(Job job, string handle, Func<Brep, T> read)
    {
        using var brep = Bind(job, handle);
        return read(brep)!;
    }

    [Op("inspect.brep.from_entity", "Whether an entity has a boundary representation")]
    static object FromEntity(Job job, string handle) =>
        With(job, handle, _ => new { bound = true, source_class = job.Find<Entity>(handle).GetRXClass().Name });

    [Op("inspect.brep.validate", "Validate the topology and geometry of a solid")]
    static object Validate(Job job, string handle) => With(job, handle, b => new { valid = b.CheckEntity() });

    [Op("inspect.brep.changed", "Whether the entity changed since its boundary representation was read")]
    static object Changed(Job job, string handle) => With(job, handle, b => new { brep_changed = b.IsBrepChanged });

    [Op("inspect.brep.validation_level", "Validation level of the boundary representation")]
    static object Level(Job job, string handle) =>
        With(job, handle, b => new { validation_level = b.ValidationLevel == ValidationLevel.NoValidation ? "no_validation" : "full_validation", status_code = 0 });

    [Op("inspect.brep.bounds", "Bounding box of the boundary representation")]
    static object Bounds(Job job, string handle) => With(job, handle, b =>
    {
        var (block, status) = Reading.Get(() => b.BoundBlock);
        using (block)
        {
            var report = new Dictionary<string, object?> { ["bounds_status"] = status, ["has_bounds"] = status == 0 };
            return status == 0 ? report.With(new { min = block!.GetMinimumPoint(), max = block.GetMaximumPoint() }) : report;
        }
    });

    [Op("inspect.brep.owner", "Whether the top-level boundary representation resolves")]
    static object Owner(Job job, string handle) => With(job, handle, b =>
    {
        var (owner, status) = Reading.Get(() => b.Brep);
        owner?.Dispose();
        return new { owner_status = status, resolved = status == 0 };
    });

    [Op("inspect.brep.solid_roundtrip", "Copy the solid back out of its boundary representation")]
    static object Roundtrip(Job job, string handle) => With(job, handle, b =>
    {
        var (solid, status) = Reading.Get(() => b.Solid);
        using (solid)
        {
            var report = new Dictionary<string, object?> { ["roundtrip_status"] = status, ["got_solid"] = solid is not null };
            return solid is null ? report : report.With(new { solid_class = solid.GetRXClass().Name });
        }
    });

    [Op("inspect.brep.from_subentpath", "Bind the whole entity through an empty subentity path")]
    static object FromPath(Job job, string handle) => With(job, handle, _ =>
    {
        var path = new FullSubentityPath([job.Id(handle)], new SubentityId(SubentityType.Null, 0L));
        var (brep, status) = Reading.Get(() => new Brep(path));
        brep?.Dispose();
        return new { path_bind_status = status, bound = status == 0 };
    });

    static object Measure(Job job, string handle, string key, Func<Brep, double> read) => With(job, handle, b =>
    {
        var (value, status) = Reading.Get(() => read(b));
        return new Dictionary<string, object?> { [key] = value, ["status_code"] = status };
    });

    [Op("compute.brep.volume", "Volume of a solid")]
    static object Volume(Job job, string handle) => Measure(job, handle, "volume", b => b.GetVolume());

    [Op("compute.brep.surface_area", "Total surface area of a solid")]
    static object Area(Job job, string handle) => Measure(job, handle, "surface_area", b => b.GetSurfaceArea());

    [Op("compute.brep.perimeter", "Perimeter length of a solid's topology")]
    static object Perimeter(Job job, string handle) => Measure(job, handle, "perimeter", b => b.GetPerimeterLength());

    [Op("compute.brep.massprops", "Volume, mass, centroid and inertia of a solid")]
    static object MassProperties(Job job, string handle) => With(job, handle, b =>
    {
        var (p, status) = Reading.Get(() => b.GetMassProperties());
        var report = new Dictionary<string, object?> { ["massprops_status"] = status };
        return status == 0 ? report.With(new { volume = p.Volume, mass = p.Mass, centroid = p.Centroid, radii_gyration = p.RadiiOfGyration, principal_moments = p.PrincipalMoments }) : report;
    });

    [Op("compute.brep.point_containment", "Whether a point is inside, outside or on a solid")]
    static object Contains(Job job, string handle, Point3d point) => With(job, handle, b =>
    {
        var containment = PointContainment.Outside;
        var status = Reading.Status(() => b.GetPointContainment(point, out containment)?.Dispose());
        var name = containment switch { PointContainment.Inside => "inside", PointContainment.OnBoundary => "on_boundary", _ => "outside" };
        return new { point, containment = name, status_code = status };
    });

    [Op("compute.brep.line_containment", "Number of hits of the infinite line through a and b on a solid")]
    static object Hits(Job job, string handle, Point3d a, Point3d b) => With(job, handle, brep =>
    {
        using var line = new Line3d(a, b);
        var (hits, status) = Reading.Get(() => brep.GetLineContainment(line, 0));
        foreach (var hit in hits ?? []) hit.Dispose();
        return new { hit_count = hits?.Length ?? 0, status_code = status };
    });
}
