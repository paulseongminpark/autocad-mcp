using System.ComponentModel;
using System.Runtime.InteropServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using static AutocadMcp.Engine.Ops.Ads;

namespace AutocadMcp.Engine.Ops;

static class Ads
{
    public const int Normal = 5100, None = 5000;

    [DllImport("accore.dll")] public static extern int acedSSAdd(in AdsName entity, in AdsName set, out AdsName result);
    [DllImport("accore.dll")] public static extern int acedSSAdd(in AdsName entity, nint set, out AdsName result);
    [DllImport("accore.dll")] public static extern int acedSSDel(in AdsName entity, in AdsName set);
    [DllImport("accore.dll")] public static extern int acedSSLength(in AdsName set, out int length);
    [DllImport("accore.dll")] public static extern int acedSSName(in AdsName set, int index, out AdsName entity);
    [DllImport("accore.dll")] public static extern int acedSSFree(in AdsName set);
    [DllImport("accore.dll")] public static extern int acedSSSetFirst(nint grips, in AdsName set);
    [DllImport("accore.dll", CharSet = CharSet.Unicode)] public static extern unsafe int acedSSGet(string mode, void* first, void* second, nint filter, out AdsName set);

    [DllImport(Libraries.Acdb, EntryPoint = "?acdbGetAdsName@@YA?AW4ErrorStatus@Acad@@AEAY01_JVAcDbObjectId@@@Z")] static extern int acdbGetAdsName(out AdsName name, nint id);

    public static AdsName Of(ObjectId id) => acdbGetAdsName(out var name, id.OldIdPtr) == 0 ? name : throw new OpError("ADS_NAME_FAILED", $"no selection name for {id.Handle}");
}

static class Selection
{
    const string Listed = "Handles of the entities to put in the set; without it the first entity of model space";
    const string Filter = "DXF name of the entities to keep, such as LINE or LWPOLYLINE,CIRCLE";
    const string Modes = "acedSSGet mode: _X whole drawing, _A all visible, _W and _C window and crossing, _WP and _CP polygons, _F fence, _P previous, _L last, _I pickfirst, empty asks the user";
    const string Corners = "Two corners for _W and _C, or the vertices for _WP, _CP and _F";

    [Op("select.entity.pick", "Ask the user to pick one entity", Needs = Needs.Document)]
    static object Pick(Job job, string prompt = "\nSelect an object: ", [Description(Input.Execute)] bool execute = false) =>
        Picked(prompt, execute, execute ? Input.Attended(job).GetEntity(new PromptEntityOptions(prompt)) : null);

    [Op("select.nentity.pick", "Ask the user to pick one entity, also inside a block", Needs = Needs.Document)]
    static object PickNested(Job job, string prompt = "\nSelect a nested object: ", [Description(Input.Execute)] bool execute = false)
    {
        var picked = execute ? Input.Attended(job).GetNestedEntity(new PromptNestedEntityOptions(prompt)) : null;
        var inside = picked?.Status == PromptStatus.OK;
        return Picked(prompt, execute, picked).With(new { containers = inside ? picked!.GetContainers() : [], transform = inside ? picked!.Transform.ToArray() : [] });
    }

    static Dictionary<string, object?> Picked(string prompt, bool execute, PromptEntityResult? picked)
    {
        var status = picked?.Status ?? PromptStatus.None;
        var found = status == PromptStatus.OK;
        return new()
        {
            ["prompt"] = prompt, ["execute_requested"] = execute, ["status_code"] = (int)status, ["status_name"] = Input.Name(status),
            ["handle"] = found ? picked!.ObjectId.Handle.ToString() : null, ["pick_point"] = found ? picked!.PickedPoint : default
        };
    }

    [Op("select.ssget.interactive", "Select entities by mode and filter", Needs = Needs.Document)]
    static object Get(Job job, [Description(Modes)] string mode = "_X", [Description(Corners)] Point3d[]? points = null, [Also("dxf_name"), Description(Filter)] string entityType = "", [Description("Defaults to true for _X, false for modes that need the user")] bool? execute = null) =>
        Get(job, mode, points, entityType, execute, false);

    [Op("select.ssget.preview", "Select entities by mode and filter, without preview highlighting", Needs = Needs.Document)]
    static object GetPreview(Job job, [Description(Modes)] string mode = "_X", [Description(Corners)] Point3d[]? points = null, [Also("dxf_name"), Description(Filter)] string entityType = "", [Description("Defaults to true for _X, false for modes that need the user")] bool? execute = null) =>
        Get(job, mode, points, entityType, execute, true);

    static object Get(Job job, string mode, Point3d[]? points, string type, bool? wanted, bool preview)
    {
        var whole = mode is "_X" or "X";
        var execute = wanted ?? whole;
        if (execute && !whole) Input.Attended(job);
        var status = None;
        var set = Empty;
        var count = 0;
        if (execute)
        {
            status = Search(mode, points ?? [], type, out var found);
            if (status == Normal)
            {
                (set, count) = Contents(found);
                acedSSFree(found);
            }
        }
        return new
        {
            mode, execute_requested = execute, status_code = status, status_name = Input.Name((PromptStatus)status),
            selection_filter_built = type.Length > 0, selection_set = set, emitted_handles = count, preview_overload = preview
        };
    }

    static unsafe int Search(string mode, Point3d[] points, string type, out AdsName set)
    {
        using var filter = type.Length > 0 ? new ResultBuffer(new TypedValue(0, type)) : null;
        using var path = new ResultBuffer([.. points.Select(p => new TypedValue(5009, p))]);
        fixed (Point3d* corner = points)
        {
            var window = points.Length == 2;
            return acedSSGet(mode, window ? corner : points.Length > 2 ? (void*)path.UnmanagedObject : null, window ? corner + 1 : null, filter?.UnmanagedObject ?? 0, out set);
        }
    }

    [Op("select.pickfirst.get", "Entities the user had selected before the command", Needs = Needs.Document)]
    static object PickFirst(Job job)
    {
        var status = Search("_I", [], "", out var set);
        var (contents, count) = status == Normal ? Contents(set) : (Empty, 0);
        if (status == Normal) acedSSFree(set);
        return new { status_code = status, status_name = Input.Name((PromptStatus)status), pickfirst = contents, emitted_handles = count };
    }

    [Op("select.pickfirst.set", "Select entities as if the user had picked them", Needs = Needs.Document)]
    static object SetPickFirst(Job job, [Description(Listed)] string[]? handles = null) => WithSet(job, handles, (_, set) => (None, acedSSSetFirst(0, set)));

    [Op("select.ss.addremove", "Add entities to a selection set and remove the first one", Needs = Needs.Document)]
    static object AddRemove(Job job, [Description(Listed)] string[]? handles = null) => WithSet(job, handles, (first, set) => (acedSSDel(first, set), None));

    [Op("select.ss.count", "Count the entities of a selection set", Needs = Needs.Document)]
    static object Count(Job job, [Description(Listed)] string[]? handles = null) => WithSet(job, handles, (_, _) => (None, None));

    [Op("select.ss.free", "Release a selection set", Needs = Needs.Document)]
    static object Free(Job job, [Description(Listed)] string[]? handles = null) => WithSet(job, handles, (_, _) => (None, None));

    static object WithSet(Job job, string[]? handles, Func<AdsName, AdsName, (int Del, int SetFirst)> use)
    {
        ObjectId[] ids = handles is null ? [.. job.ModelSpace().Cast<ObjectId>().Take(1)] : [.. handles.Select(h => job.Id(h))];
        if (ids.Length == 0) throw new OpError("NO_ENTITY", "there is no entity to select");
        var status = acedSSAdd(Of(ids[0]), 0, out var set);
        foreach (var id in ids.Skip(1)) acedSSAdd(Of(id), set, out set);
        var (contents, count) = Contents(set);
        var (del, setFirst) = use(Of(ids[0]), set);
        acedSSFree(set);
        return new
        {
            first_handle = ids[0], add_status = status, count_after_add = count, selection_set = contents, emitted_handles = count,
            del_status = del, setfirst_status = setFirst, freed_before_return = true
        };
    }

    static readonly object Empty = new { count = 0, handles = Array.Empty<string>() };

    static (object Set, int Count) Contents(in AdsName set)
    {
        var status = acedSSLength(set, out var count);
        var handles = new string[count];
        for (var i = 0; i < count; i++)
        {
            acedSSName(set, i, out var entity);
            handles[i] = new ObjectId((nint)entity.name1).Handle.ToString();
        }
        return (new { length_status = status, length_status_name = Input.Name((PromptStatus)status), count, handles }, count);
    }
}
