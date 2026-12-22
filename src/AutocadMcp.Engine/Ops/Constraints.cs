using System.ComponentModel;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using static AutocadMcp.Engine.Ops.AssocNetworks;
using Kind = Autodesk.AutoCAD.DatabaseServices.GeometricalConstraint.ConstraintType;

namespace AutocadMcp.Engine.Ops;

static class Constraints
{
    const string GroupHelp = "constraint group to add to; a new one is created when left out";

    static Assoc2dConstraintGroup Open(Job job, string handle, bool write = false) => job.Open<Assoc2dConstraintGroup>(handle, write, "GROUP_NOT_FOUND");

    static Assoc2dConstraintGroup OpenOrCreate(Job job, string handle)
    {
        if (handle.Length > 0) return job.Open<Assoc2dConstraintGroup>(handle, true, "CONSTRAINT_GROUP_FAILED");
        var group = new Assoc2dConstraintGroup(new Plane());
        Try("CONSTRAINT_GROUP_FAILED", () => Post(job, group));
        return group;
    }

    static FullSubentityPath Edge(ObjectId id, long index = 1) => new([id], new SubentityId(SubentityType.Edge, index));

    static ConstrainedGeometry Constrain(Assoc2dConstraintGroup group, FullSubentityPath path)
    {
        try { return group.AddConstrainedGeometry(path); }
        catch (Autodesk.AutoCAD.Runtime.Exception e) when (e.ErrorStatus == ErrorStatus.AlreadyInGroup) { return group.GetConstrainedGeometry(path, false); }
    }

    static GeometricalConstraint At(Assoc2dConstraintGroup group, int index)
    {
        var all = group.Constraints;
        return index >= 0 && index < all.Length ? all[index] : throw new OpError("CONSTRAINT_INDEX_OOR", $"constraint_index out of range (have {all.Length})");
    }

    [Op("define.constraint.group", "Create an empty 2D constraint group on the world XY plane", Writes = true)]
    static object Create(Job job) => new { created = true, group_handle = OpenOrCreate(job, "").Handle, evaluated = false };

    [Op("define.constraint.addGeometry", "Put the first edge of an entity under a constraint group", Writes = true)]
    static object AddGeometry(Job job, [Also("handle")] string targetHandle, [Also("constraint_group_handle")][Description(GroupHelp)] string groupHandle = "")
    {
        var group = OpenOrCreate(job, groupHandle);
        var path = Edge(job.Id(targetHandle, "ADD_GEOMETRY_FAILED"));
        ConstrainedGeometry? geometry = null;
        var before = group.ConstrainedGeometries.Length;
        Try("ADD_GEOMETRY_FAILED", () => geometry = Constrain(group, path));
        return new { added = true, already_in_group = group.ConstrainedGeometries.Length == before, group_handle = group.Handle, target_handle = targetHandle, geometry_class = geometry!.GetRXClass().Name, evaluated = false };
    }

    [Op("define.constraint.geometric", "Add a geometric constraint to one entity or between two", Writes = true)]
    static object Geometric(Job job, [Also("handle")] string targetHandle, string targetHandle2 = "",
        [Description("horizontal, vertical, parallel, perpendicular, normal, collinear, coincident, concentric, tangent, equal_radius, equal_length or fix")] string constraintType = "horizontal",
        [Also("constraint_group_handle")][Description(GroupHelp)] string groupHandle = "")
    {
        if (!Enum.TryParse<Kind>(constraintType.Replace("_", ""), true, out var kind)) throw new OpError("INVALID_ARGUMENT", $"unknown constraint_type {constraintType}");
        var paths = Targets(job, targetHandle, targetHandle2).Select(id => Edge(id)).ToArray();
        var group = OpenOrCreate(job, groupHandle);
        Try("CONSTRAINT_CREATE_FAILED", () => group.AddGeometricalConstraint(kind, [.. paths.Select(p => Constrain(group, p))]));
        return Made(group, paths.Length);
    }

    [Op("define.constraint.autoConstrain", "Find and add the geometric constraints that already hold between the edges of one or two entities", Writes = true)]
    static object Auto(Job job, [Also("handle")] string targetHandle, string targetHandle2 = "", [Also("constraint_group_handle")][Description(GroupHelp)] string groupHandle = "")
    {
        var paths = Targets(job, targetHandle, targetHandle2).SelectMany(id => AssocDependencies.Subentities(job.Open<Entity>(id), SubentityType.Edge).Select(s => new FullSubentityPath([id], s))).ToArray();
        var group = OpenOrCreate(job, groupHandle);
        Try("CONSTRAINT_CREATE_FAILED", () => group.AutoConstrain(paths, Tolerance.Global, null));
        return Made(group, paths.Length);
    }

    static ObjectId[] Targets(Job job, string first, string second) =>
        [job.Id(first, "TARGET_NOT_FOUND"), .. second.Length == 0 ? Array.Empty<ObjectId>() : [job.Id(second, "TARGET_NOT_FOUND")]];

    static object Made(Assoc2dConstraintGroup group, int paths) => new { created = true, errorstatus = 0, group_handle = group.Handle, path_count = paths, constraint_count = group.Constraints.Length, evaluated = false };

    [Op("define.constraint.dimensional.distance", "Fix the distance between two entities at its present value", Writes = true)]
    static object Distance(Job job, [Also("handle")] string targetHandle, string targetHandle2 = "", [Also("constraint_group_handle")][Description(GroupHelp)] string groupHandle = "") =>
        Dimensional(job, targetHandle, targetHandle2, groupHandle, "d", (group, g, value) =>
            group.AddDistanceConstraint(g[0], g[^1], DistanceConstraint.DistanceDirectionType.NotDirected, value, ObjectId.Null, default, null));

    [Op("define.constraint.dimensional.angle", "Fix the angle between two lines at its present value", Writes = true)]
    static object Angle(Job job, [Also("handle")] string targetHandle, string targetHandle2 = "", [Also("constraint_group_handle")][Description(GroupHelp)] string groupHandle = "") =>
        Dimensional(job, targetHandle, targetHandle2, groupHandle, "ang", (group, g, value) => g is [ConstrainedLine a, ConstrainedLine b]
            ? group.AddAngularConstraint(a, b, AngularConstraint.AngularSectorType.ParallelAntiClockwise, value, ObjectId.Null)
            : throw new OpError("DIMENSIONAL_CONSTRAINT_FAILED", "the angle needs two lines"));

    [Op("define.constraint.dimensional.radiusDiameter", "Fix the radius of a circle or arc at its present value", Writes = true)]
    static object Radius(Job job, [Also("handle")] string targetHandle, string targetHandle2 = "", [Also("constraint_group_handle")][Description(GroupHelp)] string groupHandle = "") =>
        Dimensional(job, targetHandle, targetHandle2, groupHandle, "rad", (group, g, value) =>
            group.AddRadiusDiameterConstraint(g[0], RadiusDiameterConstraint.RadDiaConstrType.CircleRadius, value, ObjectId.Null));

    static object Dimensional(Job job, string first, string second, string groupHandle, string prefix, Func<Assoc2dConstraintGroup, ConstrainedGeometry[], ObjectId, ExplicitConstraint> add)
    {
        var targets = Targets(job, first, second);
        var group = OpenOrCreate(job, groupHandle);
        AssocVariable? variable = null;
        ExplicitConstraint? made = null;
        Try("DIMENSIONAL_CONSTRAINT_FAILED", () =>
        {
            var geometry = targets.Select(t => Constrain(group, Edge(t))).ToArray();
            variable = Parameters.Create(job, prefix + "1", "1");
            var value = new AssocValueDependency { IsReadDependency = true };
            job.Db.AddDBObject(value);
            job.Tr.AddNewlyCreatedDBObject(value, true);
            group.AddDependency(value.ObjectId, true);
            var compound = new CompoundObjectId();
            compound.Set(variable.ObjectId, job.Db);
            value.AttachToObject(compound);
            value.DowngradeOpen();
            variable.DowngradeOpen();
            made = add(group, geometry, value.ObjectId);
        });
        return new { created = true, errorstatus = 0, group_handle = group.Handle, target_handle = first, target_handle2 = second, variable_handle = variable!.Handle, measured = made!.MeasuredValue, evaluated = false };
    }

    [Op("edit.constraint.delete", "Delete one constraint of a group", Writes = true)]
    static object Delete(Job job, [Also("handle")] string groupHandle, int constraintIndex = 0)
    {
        var group = Open(job, groupHandle, true);
        var constraint = At(group, constraintIndex);
        var name = constraint.GetRXClass().Name;
        Try("DELETE_CONSTRAINT_FAILED", () => group.DeleteConstraint(constraint));
        return new { deleted = true, group_handle = groupHandle, constraint_index = constraintIndex, constraint_class = name };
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
