using System.ComponentModel;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using static AutocadMcp.Engine.Ops.AssocNetworks;
using Kind = Autodesk.AutoCAD.DatabaseServices.GeometricalConstraint.ConstraintType;

namespace AutocadMcp.Engine.Ops;

static class Constraints
{
    const string GroupHelp = "constraint group to add to; when left out, the group the space already has, or else a new one";

    static Assoc2dConstraintGroup Open(Job job, string handle, bool write = false) => job.Open<Assoc2dConstraintGroup>(handle, write, "GROUP_NOT_FOUND");

    static Assoc2dConstraintGroup OpenOrCreate(Job job, string handle, ObjectId block)
    {
        if (handle.Length > 0) return job.Open<Assoc2dConstraintGroup>(handle, true, "CONSTRAINT_GROUP_FAILED");
        var network = Of(block, true);
        var present = job.Open<AssocNetwork>(network).GetActions.Cast<ObjectId>().Select(id => job.Open<AssocAction>(id)).OfType<Assoc2dConstraintGroup>().FirstOrDefault(g => g.WorkPlane.IsCoplanarTo(new Plane()));
        return present is null ? New(job, network) : job.Open<Assoc2dConstraintGroup>(present.ObjectId, true);
    }

    static Assoc2dConstraintGroup New(Job job, ObjectId network)
    {
        var group = new Assoc2dConstraintGroup(new Plane());
        return Try("CONSTRAINT_GROUP_FAILED", () => { Post(job, group, network); return group; });
    }

    static ObjectId Block(ObjectId target)
    {
        using var found = target.Open(OpenMode.ForRead);
        return found is Entity entity ? entity.OwnerId : throw new OpError("WRONG_OBJECT_TYPE", $"{target.Handle} is {target.ObjectClass.Name}, not Entity");
    }

    static FullSubentityPath Edge(ObjectId id, long index = 1) => new([id], new SubentityId(SubentityType.Edge, index));

    static ConstrainedGeometry Constrain(Assoc2dConstraintGroup group, FullSubentityPath path)
    {
        try { return group.AddConstrainedGeometry(path); }
        catch (Autodesk.AutoCAD.Runtime.Exception e) when (e.ErrorStatus == ErrorStatus.AlreadyInGroup) { return group.GetConstrainedGeometry(path, false); }
    }

    static ConstrainedImplicitPoint[] Points(ConstrainedGeometry geometry, params ImplicitPointType[] types) =>
        geometry is ConstrainedCurve curve ? [.. curve.ConstrainedImplicitPoints.Where(p => types.Contains(p.PointType))] : [];

    static ConstrainedGeometry[] Nearest(ConstrainedGeometry[] pair)
    {
        ConstrainedImplicitPoint[] Of(ConstrainedGeometry g) => Points(g, ImplicitPointType.StartImplicit, ImplicitPointType.EndImplicit, ImplicitPointType.CenterImplicit);
        return pair is [var a, var b] && Of(a).SelectMany(p => Of(b).Select(q => (p, q))).OrderBy(x => x.p.Point.DistanceTo(x.q.Point)).FirstOrDefault() is { p: not null } near ? [near.p, near.q] : pair;
    }

    static GeometricalConstraint At(Assoc2dConstraintGroup group, int index)
    {
        var all = group.Constraints;
        return index >= 0 && index < all.Length ? all[index] : throw new OpError("CONSTRAINT_INDEX_OOR", $"constraint_index out of range (have {all.Length})");
    }

    [Op("define.constraint.group", "Create an empty 2D constraint group on the world XY plane", Writes = true)]
    static object Create(Job job)
    {
        var group = New(job, Of(SymbolUtilityServices.GetBlockModelSpaceId(job.Db), true));
        return new { created = true, group_handle = group.Handle, evaluated = Settle(job, group) };
    }

    [Op("define.constraint.addGeometry", "Put the first edge of an entity under a constraint group", Writes = true)]
    static object AddGeometry(Job job, [Also("handle")] string targetHandle, [Also("constraint_group_handle")][Description(GroupHelp)] string groupHandle = "")
    {
        var target = job.Id(targetHandle, "ADD_GEOMETRY_FAILED");
        var group = OpenOrCreate(job, groupHandle, Block(target));
        var path = Edge(target);
        var before = group.ConstrainedGeometries.Length;
        var geometry = Try("ADD_GEOMETRY_FAILED", () => Constrain(group, path));
        return new { added = true, already_in_group = group.ConstrainedGeometries.Length == before, group_handle = group.Handle, target_handle = targetHandle, geometry_class = geometry.GetRXClass().Name, evaluated = Settle(job, group) };
    }

    [Op("define.constraint.geometric", "Add a geometric constraint to one entity or between two; the entities move to satisfy it", Writes = true)]
    static object Geometric(Job job, [Also("handle")] string targetHandle, string targetHandle2 = "",
        [Description("horizontal, vertical, parallel, perpendicular, collinear, coincident (joins the nearest end or centre points), concentric, tangent, equal_radius, equal_length or fix")] string constraintType = "horizontal",
        [Also("constraint_group_handle")][Description(GroupHelp)] string groupHandle = "")
    {
        if (!Enum.TryParse<Kind>(constraintType.Replace("_", ""), true, out var kind)) throw new OpError("INVALID_ARGUMENT", $"unknown constraint_type {constraintType}");
        var targets = Targets(job, targetHandle, targetHandle2);
        var group = OpenOrCreate(job, groupHandle, Block(targets[0]));
        Try("CONSTRAINT_CREATE_FAILED", () =>
        {
            ConstrainedGeometry[] geometry = [.. targets.Select(t => Constrain(group, Edge(t)))];
            return group.AddGeometricalConstraint(kind, kind == Kind.Coincident ? Nearest(geometry) : geometry);
        });
        return Made(job, group, targets.Length);
    }

    [Op("define.constraint.autoConstrain", "Find the geometric constraints that already hold between the edges of one or two entities, and add them", Writes = true)]
    static object Auto(Job job, [Also("handle")] string targetHandle, string targetHandle2 = "", [Also("constraint_group_handle")][Description(GroupHelp)] string groupHandle = "")
    {
        var targets = Targets(job, targetHandle, targetHandle2);
        FullSubentityPath[] paths = [.. targets.SelectMany(id => AssocDependencies.Subentities(job.Open<Entity>(id), SubentityType.Edge).Select(s => new FullSubentityPath([id], s)))];
        if (paths.Length == 0) throw new OpError("CONSTRAINT_CREATE_FAILED", "these entities have no edges that constraints can hold");
        var group = OpenOrCreate(job, groupHandle, Block(targets[0]));
        var found = Try("CONSTRAINT_CREATE_FAILED", () =>
        {
            foreach (var path in paths) Constrain(group, path);
            var before = group.Constraints.Length;
            group.AutoConstrain(paths, new Tolerance(1e-6, 1e-6), null);
            return group.Constraints.Length - before;
        });
        return Made(job, group, paths.Length, found > 0);
    }

    static ObjectId[] Targets(Job job, string first, string second, string missing = "TARGET_NOT_FOUND") =>
        [.. (second.Length == 0 ? [first] : new[] { first, second }).Select(handle => job.Editable(job.Id(handle, missing)))];

    static object Made(Job job, Assoc2dConstraintGroup group, int paths, bool created = true) =>
        new { created, errorstatus = 0, group_handle = group.Handle, path_count = paths, evaluated = Evaluate(job, "CONSTRAINT_CREATE_FAILED"), constraint_count = group.Constraints.Length };

    [Op("define.constraint.dimensional.distance", "Fix the length of one entity, or the distance between two, at its present value. Lines are measured across, circles and arcs from their centre", Writes = true)]
    static object Distance(Job job, [Also("handle")] string targetHandle, string targetHandle2 = "", [Also("constraint_group_handle")][Description(GroupHelp)] string groupHandle = "") =>
        Dimensional(job, targetHandle, targetHandle2, groupHandle, "d", g => Span(g) switch
        {
            [ConstrainedPoint a, ConstrainedPoint b] => a.Point.DistanceTo(b.Point),
            [ConstrainedLine a, ConstrainedPoint b] => new Line3d(a.PointOnLine, a.Direction).GetDistanceTo(b.Point),
            [ConstrainedPoint a, ConstrainedLine b] => new Line3d(b.PointOnLine, b.Direction).GetDistanceTo(a.Point),
            [ConstrainedLine a, ConstrainedLine b] when a.Direction.IsParallelTo(b.Direction) => new Line3d(a.PointOnLine, a.Direction).GetDistanceTo(b.PointOnLine),
            [ConstrainedLine, ConstrainedLine] => throw new OpError("DIMENSIONAL_CONSTRAINT_FAILED", "the two lines are not parallel, so there is no single distance between them"),
            _ => throw new OpError("DIMENSIONAL_CONSTRAINT_FAILED", "a distance needs an entity with two ends, or two entities that are lines, circles or arcs")
        }, (group, g, value) => group.AddDistanceConstraint(Span(g)[0], Span(g)[1], DistanceConstraint.DistanceDirectionType.NotDirected, value, ObjectId.Null, default, null));

    static ConstrainedGeometry[] Span(ConstrainedGeometry[] g) => g.Length == 1
        ? Points(g[0], ImplicitPointType.StartImplicit, ImplicitPointType.EndImplicit)
        : [.. g.Select(x => x is ConstrainedLine ? x : Points(x, ImplicitPointType.CenterImplicit).FirstOrDefault() ?? x)];

    [Op("define.constraint.dimensional.angle", "Fix the angle between two lines at its present value", Writes = true)]
    static object Angle(Job job, [Also("handle")] string targetHandle, string targetHandle2 = "", [Also("constraint_group_handle")][Description(GroupHelp)] string groupHandle = "") =>
        Dimensional(job, targetHandle, targetHandle2, groupHandle, "ang",
            g => g is [ConstrainedLine a, ConstrainedLine b] ? a.Direction.GetAngleTo(b.Direction, Vector3d.ZAxis) * 180 / Math.PI : throw new OpError("DIMENSIONAL_CONSTRAINT_FAILED", "an angle needs two lines"),
            (group, g, value) => group.AddAngularConstraint((ConstrainedLine)g[0], (ConstrainedLine)g[1], AngularConstraint.AngularSectorType.ParallelAntiClockwise, value, ObjectId.Null));

    [Op("define.constraint.dimensional.radiusDiameter", "Fix the radius of a circle or arc at its present value", Writes = true)]
    static object Radius(Job job, [Also("handle")] string targetHandle, [Also("constraint_group_handle")][Description(GroupHelp)] string groupHandle = "") =>
        Dimensional(job, targetHandle, "", groupHandle, "rad",
            g => g[0] is ConstrainedCircle c ? c.Radius : throw new OpError("DIMENSIONAL_CONSTRAINT_FAILED", "a radius needs a circle or an arc"),
            (group, g, value) => group.AddRadiusDiameterConstraint(g[0], RadiusDiameterConstraint.RadDiaConstrType.CircleRadius, value, ObjectId.Null));

    static object Dimensional(Job job, string first, string second, string groupHandle, string prefix, Func<ConstrainedGeometry[], double> measure, Func<Assoc2dConstraintGroup, ConstrainedGeometry[], ObjectId, ExplicitConstraint> add)
    {
        var targets = Targets(job, first, second, "DIMENSIONAL_CONSTRAINT_FAILED");
        var group = OpenOrCreate(job, groupHandle, Block(targets[0]));
        var variable = Try("DIMENSIONAL_CONSTRAINT_FAILED", () =>
        {
            ConstrainedGeometry[] geometry = [.. targets.Select(t => Constrain(group, Edge(t)))];
            var made = Parameters.Create(job, group.OwnerId, Parameters.FreeName(job, group.OwnerId, prefix), Parameters.Text(measure(geometry)));
            var value = new AssocValueDependency { IsReadDependency = true };
            job.Db.AddDBObject(value);
            job.Tr.AddNewlyCreatedDBObject(value, true);
            AssocDependencies.Attach(job, value, made.ObjectId);
            add(group, geometry, value.ObjectId);
            return made;
        });
        var evaluated = Evaluate(job, "DIMENSIONAL_CONSTRAINT_FAILED");
        return new { created = true, errorstatus = 0, group_handle = group.Handle, target_handle = first, target_handle2 = second, evaluated, variable_handle = variable.Handle, name = variable.Name, value = Parameters.Read(variable) };
    }

    [Op("edit.constraint.delete", "Delete one constraint of a group", Writes = true)]
    static object Delete(Job job, [Also("handle")] string groupHandle, int constraintIndex = 0)
    {
        var group = Open(job, groupHandle, true);
        var constraint = At(group, constraintIndex);
        var name = constraint.GetRXClass().Name;
        Try("DELETE_CONSTRAINT_FAILED", () => { group.DeleteConstraint(constraint); return constraint; });
        return new { deleted = true, group_handle = groupHandle, constraint_index = constraintIndex, constraint_class = name, evaluated = Evaluate(job) };
    }

    [Op("inspect.constraint.enumerate", "List the constraints of a group")]
    static object List(Job job, [Also("handle")] string groupHandle)
    {
        var all = Open(job, groupHandle).Constraints;
        return new { group_handle = groupHandle, constraint_count = all.Length, constraints = all.Select((c, index) => new { index, @class = c.GetRXClass().Name, enabled = c.IsEnabled, active = c.IsActive }).ToArray() };
    }

    [Op("inspect.constraint.node", "State of one constraint of a group")]
    static object Node(Job job, [Also("handle")] string groupHandle, int constraintIndex = 0)
    {
        var c = At(Open(job, groupHandle), constraintIndex);
        return new { group_handle = groupHandle, constraint_index = constraintIndex, @class = c.GetRXClass().Name, enabled = c.IsEnabled, active = c.IsActive, implied = c.IsImplied, @internal = c.IsInternal };
    }

    [Op("inspect.constraint.status", "Associative status of a constraint group and how much it holds")]
    static object Status(Job job, [Also("handle")] string groupHandle)
    {
        var group = Open(job, groupHandle);
        return new { group_handle = groupHandle, assoc_status = Name(group.Status), constraint_count = group.Constraints.Length, constrained_geometry_count = group.ConstrainedGeometries.Length };
    }

    [Op("config.constraint.globalCallback", "Whether a constraint callback is registered and whether new constraints are checked")]
    static object Callback(Job job) => new
    {
        mode = "introspection_only", global_callback_available = Assoc2dConstraintGroup.GlobalCallback() is not null,
        do_not_check_newly_added_constraints = AssocNative.SkipsNewConstraintChecks(), mutation_allowed = false, evaluated = false
    };
}
