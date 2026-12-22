using System.ComponentModel;
using System.Collections;
using Autodesk.AutoCAD.DatabaseServices;

namespace AutocadMcp.Engine.Ops;

static class AssocNetworks
{
    static readonly string[] Statuses = ["up_to_date", "changed_directly", "changed_transitively", "changed_no_difference", "failed_to_evaluate", "erased", "suppressed", "unresolved"];

    public static string Name(AssocStatus status) => Statuses[(int)status];

    public static ObjectId Find(Job job) => AssocNetwork.GetInstanceFromDatabase(job.Db, false, "");

    public static AssocNetwork OpenOrCreate(Job job) => job.Open<AssocNetwork>(AssocNetwork.GetInstanceFromDatabase(job.Db, true, ""), true);

    public static ObjectId Of(ObjectId block, bool create) => AssocNetwork.GetInstanceFromObject(block, create, true, "");

    public static AssocNetwork Post(Job job, AssocAction action, ObjectId owner)
    {
        var network = job.Open<AssocNetwork>(owner, true);
        job.Db.AddDBObject(action);
        job.Tr.AddNewlyCreatedDBObject(action, true);
        network.AddAction(action.ObjectId, true);
        return network;
    }

    public static T Try<T>(string code, Func<T> change)
    {
        try { return change(); }
        catch (Autodesk.AutoCAD.Runtime.Exception e) { throw new OpError(code, e.Message, new { errorstatus = (int)e.ErrorStatus }); }
    }

    public static void Try(string code, Action change) => Try(code, () => { change(); return true; });

    public static bool Evaluate(Job job, string? refusal = null)
    {
        if (AssocNative.EvaluationDisabled(job.Db)) return false;
        var failing = refusal is null ? [] : Failing(job);
        AssocManager.EvaluateTopLevelNetwork(job.Db, null, 0);
        if (refusal is not null && Failing(job).Except(failing).Any()) throw new OpError(refusal, "AutoCAD cannot solve the constraints with this change; it conflicts with the ones already there");
        return true;
    }

    static ObjectId[] Failing(Job job)
    {
        IEnumerable<AssocAction> Within(ObjectId network) => job.Open<AssocNetwork>(network).GetActions.Cast<ObjectId>().Select(id => job.Open<AssocAction>(id)).SelectMany(a => a is AssocNetwork ? Within(a.ObjectId) : [a]);
        return Find(job) is { IsNull: false } top ? [.. Within(top).Where(a => a.Status == AssocStatus.FailedToEvaluateAssocStatus).Select(a => a.ObjectId)] : [];
    }

    public static bool Settle(Job job, AssocAction action)
    {
        MarkComputed(job, action);
        var evaluated = Evaluate(job);
        MarkComputed(job, action);
        return evaluated;
    }

    static void MarkComputed(Job job, AssocAction action)
    {
        if (action.IsErased || !HasNothingToCompute(action)) return;
        foreach (var changed in action.GetDependencies(true, true).Cast<ObjectId>().Select(id => job.Open<AssocDependency>(id)).Where(d => d.Status != AssocStatus.IsUpToDateAssocStatus))
        {
            changed.UpgradeOpen();
            changed.SetStatus(AssocStatus.IsUpToDateAssocStatus, false);
        }
        if (action.Status != AssocStatus.IsUpToDateAssocStatus) action.SetStatus(AssocStatus.IsUpToDateAssocStatus, false, false);
    }

    static bool HasNothingToCompute(AssocAction action) => action switch
    {
        Assoc2dConstraintGroup group => group.Constraints.All(c => c.IsInternal || c.IsImplied),
        AssocNetwork or AssocVariable => false,
        _ => action.ActionBody.IsNull
    };

    [Op("inspect.assocnetwork.get", "Top-level associative network of the drawing and how many actions it owns")]
    static object Get(Job job) => Find(job) is { IsNull: false } id
        ? new { present = true, network_handle = id, action_count = job.Open<AssocNetwork>(id).GetActions.Count }
        : new { present = false, action_count = 0 };

    [Op("inspect.assocnetwork.iterate", "List the actions of the top-level associative network with their status; a network inside it, such as the one of model space, lists its own actions in turn")]
    static object Iterate(Job job)
    {
        var id = Find(job);
        var actions = id.IsNull ? [] : Actions(job, job.Open<AssocNetwork>(id));
        return new { network_present = !id.IsNull, action_count = actions.Length, actions };
    }

    static object[] Actions(Job job, AssocNetwork network) => [.. network.GetActions.Cast<ObjectId>().Select(id => job.Open<AssocAction>(id))
        .Select(a => new { handle = a.Handle, @class = a.GetRXClass().Name, owner = a.OwnerId, assoc_status = Name(a.Status), actions = a is AssocNetwork inner ? Actions(job, inner) : null })];

    [Op("inspect.assocmanager.state", "Whether associative evaluation is off, whether a network exists and how many actions it owns")]
    static object State(Job job)
    {
        var id = Find(job);
        return new { evaluation_disabled = AssocNative.EvaluationDisabled(job.Db), network_present = !id.IsNull, action_count = id.IsNull ? 0 : job.Open<AssocNetwork>(id).GetActions.Count };
    }

    [Op("config.assocmanager.evalDisabler", "Read or switch associative evaluation of this drawing. While it is off, actions, dependencies and constraints can be built over several calls; it stays off until it is switched on again", Writes = true)]
    static object Disabler(Job job, [Description("true stops evaluation, false starts it again; leave out to only read")] bool? disable = null)
    {
        var before = AssocNative.EvaluationDisabled(job.Db);
        if (disable is not { } wanted) return new { queried = true, toggled = false, is_disabled = before };
        AssocNative.DisableEvaluation(job.Db, wanted);
        return new { queried = true, toggled = true, was_disabled = before, in_scope_disabled = AssocNative.EvaluationDisabled(job.Db) };
    }

    [Op("config.assoceval.callback", "Count the registered associative evaluation callbacks and their orders")]
    static object Callbacks(Job job)
    {
        ArrayList callbacks = [], orders = [];
        AssocManager.GetGlobalEvaluationCallbacks(ref callbacks, ref orders);
        return new { mode = "introspection_only", registered_callback_count = callbacks.Count, orders = orders.Cast<int>().ToArray(), mutation_allowed = false, evaluated = false };
    }

    [Op("define.assocaction.create", "Create an associative action in the top-level network", Writes = true)]
    static object Create(Job job)
    {
        var action = new AssocAction();
        var network = Post(job, action, OpenOrCreate(job).ObjectId);
        return new { created = true, action_handle = action.Handle, network_handle = network.Handle, evaluated = Settle(job, action) };
    }

    [Op("define.assocaction.valueParam", "Store a named number on an associative action", Writes = true)]
    static object ValueParam(Job job, [Also("handle")] string actionHandle, string name, double value = 0)
    {
        if (name.Length == 0) throw new OpError("MISSING_ARG", "name is required");
        var action = job.Open<AssocAction>(actionHandle, true, "ACTION_NOT_FOUND");
        Try("SET_VALUEPARAM_FAILED", () => AssocNative.SetValueParam(action, name, value));
        return new { set = true, action_handle = actionHandle, name, value, evaluated = Settle(job, action) };
    }

    [Op("define.assocnetwork.addAction", "Add an existing action to the top-level network", Writes = true)]
    static object Add(Job job, [Also("handle")] string actionHandle)
    {
        var action = job.Id(actionHandle, "ACTION_NOT_FOUND");
        var network = OpenOrCreate(job);
        Try("ADD_ACTION_FAILED", () => network.AddAction(action, true));
        return new { added = true, action_handle = actionHandle, network_handle = network.Handle, evaluated = Settle(job, job.Open<AssocAction>(action, true)) };
    }

    [Op("edit.assocnetwork.removeAction", "Take an action out of the top-level network", Writes = true)]
    static object Remove(Job job, [Also("handle")] string actionHandle, [Description("also erase the action")] bool erase = false)
    {
        var action = job.Id(actionHandle, "ACTION_NOT_FOUND");
        var id = Find(job);
        if (id.IsNull) throw new OpError("NETWORK_UNAVAILABLE", "the drawing has no associative network");
        var network = job.Open<AssocNetwork>(id, true);
        Try("REMOVE_ACTION_FAILED", () => network.RemoveAction(action, erase));
        return new { removed = true, action_handle = actionHandle, erased = erase, network_handle = network.Handle, evaluated = Evaluate(job) };
    }

    [Op("inspect.assocaction.requestToEvaluate", "Mark an action as changed so that the next evaluation recomputes it", Writes = true)]
    static object Request(Job job, [Also("handle")] string actionHandle)
    {
        var action = job.Open<AssocAction>(actionHandle, true, "ACTION_NOT_FOUND");
        var before = Name(action.Status);
        Try("SET_STATUS_FAILED", () => action.SetStatus(AssocStatus.ChangedDirectlyAssocStatus, false, false));
        return new { marked = true, action_handle = actionHandle, status_before = before, status_after = Name(action.Status), evaluated = false, note = "status mark only; solver not invoked" };
    }
}
