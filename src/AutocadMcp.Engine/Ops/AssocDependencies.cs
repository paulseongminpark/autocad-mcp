using System.ComponentModel;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using static AutocadMcp.Engine.Ops.AssocNetworks;

namespace AutocadMcp.Engine.Ops;

static class AssocDependencies
{
    const string SubentType = "0 edge, 1 face, 2 vertex";

    static SubentityType Kind(int subentType) => subentType switch
    {
        0 => SubentityType.Edge,
        1 => SubentityType.Face,
        2 => SubentityType.Vertex,
        _ => throw new OpError("INVALID_ARGUMENT", $"subent_type is {SubentType}")
    };

    public static SubentityId[] Subentities(Entity entity, SubentityType type)
    {
        var protocol = entity.QueryX(RXObject.GetClass(typeof(AssocPersSubentityIdPE)));
        return protocol == 0 ? [] : ((AssocPersSubentityIdPE)RXObject.Create(protocol, false)).GetAllSubentities(entity, type);
    }

    static T Post<T>(Job job, string actionHandle, T dependency, out AssocAction action) where T : AssocDependency
    {
        var owner = action = job.Open<AssocAction>(actionHandle, true, "ACTION_NOT_FOUND");
        Try("ADD_DEPENDENCY_FAILED", () =>
        {
            job.Db.AddDBObject(dependency);
            job.Tr.AddNewlyCreatedDBObject(dependency, true);
            owner.AddDependency(dependency.ObjectId, true);
        });
        return dependency;
    }

    public static void Attach(Job job, AssocDependency dependency, ObjectId target)
    {
        var compound = new CompoundObjectId();
        compound.Set(target, job.Db);
        Try("SET_DEPENDENT_FAILED", () => dependency.AttachToObject(compound));
        if (!dependency.IsAttachedToObject) throw new OpError("SET_DEPENDENT_FAILED", $"the dependency did not attach to {target.Handle}");
    }

    [Op("define.assocaction.addDependency", "Hand an existing dependency to an action", Writes = true)]
    static object Add(Job job, [Also("handle")] string actionHandle, string dependencyHandle)
    {
        var dependency = job.Id(dependencyHandle, "DEP_NOT_FOUND");
        var action = job.Open<AssocAction>(actionHandle, true, "ACTION_NOT_FOUND");
        Try("ADD_DEPENDENCY_FAILED", () => action.AddDependency(dependency, true));
        return new { attached = true, action_handle = actionHandle, dependency_handle = dependencyHandle, evaluated = Settle(job, action) };
    }

    [Op("inspect.assocaction.dependencies", "List the dependencies of an action")]
    static object List(Job job, [Also("handle")] string actionHandle)
    {
        object[] dependencies = [.. job.Open<AssocAction>(actionHandle, missing: "ACTION_NOT_FOUND").GetDependencies(true, true).Cast<ObjectId>().Select(id => job.Open<AssocDependency>(id))
            .Select(d => new { handle = d.Handle, is_read = d.IsReadDependency, is_write = d.IsWriteDependency, order = d.Order, dependent_on = d.DependentOnObject.Handle, assoc_status = Name(d.Status) })];
        return new { action_handle = actionHandle, dependency_count = dependencies.Length, dependencies };
    }

    [Op("define.assocdependency.attach", "Make an action depend on an object", Writes = true)]
    static object Attach(Job job, string actionHandle, string targetHandle, [Description("the action changes the object; otherwise it only reads it")] bool isWrite = false, int order = 0)
    {
        var target = job.Id(targetHandle, "TARGET_NOT_FOUND");
        var dependency = Post(job, actionHandle, new AssocDependency { IsReadDependency = !isWrite, IsWriteDependency = isWrite, Order = order }, out var action);
        Attach(job, dependency, target);
        return new { created = true, attached = true, dependency_handle = dependency.Handle, action_handle = actionHandle, target_handle = targetHandle, is_write = isWrite, evaluated = Settle(job, action) };
    }

    [Op("define.assocgeomdependency.subent", "Make an action depend on one edge, face or vertex of an entity", Writes = true)]
    static object Geometry(Job job, string actionHandle, string targetHandle, [Description(SubentType)] int subentType = 0, int subentIndex = 0) => Subentity(job, actionHandle, targetHandle, subentType, subentIndex, "geom");

    [Op("define.georef.subent", "Refer to one edge, face or vertex of an entity from an action", Writes = true)]
    static object Reference(Job job, string actionHandle, string targetHandle, [Description(SubentType)] int subentType = 0, int subentIndex = 0) => Subentity(job, actionHandle, targetHandle, subentType, subentIndex, "georef");

    static object Subentity(Job job, string actionHandle, string targetHandle, int subentType, int subentIndex, string kind)
    {
        var target = job.Id(targetHandle, "TARGET_NOT_FOUND");
        var subentity = new SubentityId(Kind(subentType), (long)subentIndex);
        var dependency = Post(job, actionHandle, new AssocGeomDependency { IsReadDependency = true }, out var action);
        Attach(job, dependency, target);
        Try("SET_SUBENTITY_FAILED", () => dependency.Subentity = subentity);
        return new { created = true, dependency_handle = dependency.Handle, action_handle = actionHandle, target_handle = targetHandle, subent_type = subentType, subent_index = subentIndex, kind, evaluated = Settle(job, action) };
    }

    [Op("define.assocvaluedependency.value", "Make an action depend on a named value", Writes = true)]
    static object Value(Job job, string actionHandle, string valueName = "")
    {
        var dependency = Post(job, actionHandle, new AssocValueDependency { IsReadDependency = true }, out var action);
        if (valueName.Length > 0) Try("SET_VALUENAME_FAILED", () => dependency.ValueName = valueName);
        return new { created = true, dependency_handle = dependency.Handle, action_handle = actionHandle, value_name = valueName, evaluated = Settle(job, action) };
    }

    [Op("define.perssubentid.resolve", "List the edges, faces or vertices of an entity that dependencies and constraints can refer to")]
    static object Resolve(Job job, [Also("handle")] string targetHandle, [Description(SubentType)] int subentType = 0)
    {
        var entity = job.Open<Entity>(targetHandle, missing: "TARGET_NOT_FOUND");
        object[] subentities = [.. Subentities(entity, Kind(subentType)).Select(s => new { subent_type = subentType, index = s.Index })];
        return new { target_handle = targetHandle, subent_type = subentType, resolved_count = subentities.Length, subentities };
    }

    [Op("inspect.assocarray.identify", "Whether an entity is an associative array, and the action body that drives it")]
    static object Array(Job job, [Also("handle")] string targetHandle)
    {
        var entity = job.Open<Entity>(targetHandle, missing: "TARGET_NOT_FOUND");
        var isArray = AssocArray.IsAssociativeArray(entity.ObjectId);
        return new { target_handle = targetHandle, is_associative_array = isArray, action_body_handle = isArray ? AssocNative.ArrayBody(entity) : ObjectId.Null };
    }
}
