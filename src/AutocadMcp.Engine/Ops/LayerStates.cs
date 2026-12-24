using System.ComponentModel;
using System.Runtime.InteropServices;
using Autodesk.AutoCAD.DatabaseServices;

namespace AutocadMcp.Engine.Ops;

static class LayerStates
{
    static readonly (string Name, int Bit)[] Masks =
    [
        ("on", (int)LayerStateMasks.On), ("frozen", (int)LayerStateMasks.Frozen), ("locked", (int)LayerStateMasks.Locked), ("plot", (int)LayerStateMasks.Plot),
        ("new_viewport", (int)LayerStateMasks.NewViewport), ("color", (int)LayerStateMasks.Color), ("linetype", (int)LayerStateMasks.LineType),
        ("lineweight", (int)LayerStateMasks.LineWeight), ("plotstyle", (int)LayerStateMasks.PlotStyle),
        ("current_viewport", (int)LayerStateMasks.CurrentViewport), ("transparency", (int)LayerStateMasks.Transparency)
    ];
    static readonly int Everything = Masks.Aggregate(0, (all, m) => all | m.Bit);
    static readonly (string Name, int Bit)[] RestoreFlags = [("do_nothing", 0), ("turn_off", 1), ("freeze", 2), ("restore_as_overrides", 4)];

    [DllImport(Libraries.Acdb, EntryPoint = "?isDependentLayerState@AcDbLayerStateManager@@QEAA_NPEB_W@Z", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.U1)]
    static extern bool IsDependent(IntPtr manager, string name);

    [DllImport(Libraries.Acdb, EntryPoint = "?restoreLayerState@AcDbLayerStateManager@@QEAA?AW4ErrorStatus@Acad@@PEB_W@Z", CharSet = CharSet.Unicode)]
    static extern int Restore(IntPtr manager, string name);

    [DllImport(Libraries.Acdb, EntryPoint = "?restoreLayerState@AcDbLayerStateManager@@QEAA?AW4ErrorStatus@Acad@@PEB_WAEBVAcDbObjectId@@HPEBW4LayerStateMask@1@@Z", CharSet = CharSet.Unicode)]
    static extern int Restore(IntPtr manager, string name, in ObjectId viewport, int flags, IntPtr clientMask);

    static string[] Named(int mask) => [.. Masks.Where(m => (mask & m.Bit) != 0).Select(m => m.Name)];

    static int Bits(string[] tokens, (string Name, int Bit)[] known, string argument) => tokens.Aggregate(0, (bits, token) =>
        bits | (Array.FindIndex(known, k => k.Name == token) is >= 0 and var i ? known[i].Bit
            : throw new OpError("INVALID_ARGUMENT", $"{argument}: unknown '{token}'; use {string.Join(", ", known.Select(k => k.Name))}")));

    static LayerStateManager Manager(Job job) =>
        job.Host == "side_database" && job.Open<BlockTable>(job.Db.BlockTableId).Cast<ObjectId>().Any(id => job.Open<BlockTableRecord>(id).IsFromExternalReference)
            ? throw new OpError(OpError.DocumentRequired, "layer states of a drawing with external references need an open document")
            : job.Db.LayerStateManager;

    static LayerStateManager Saved(Job job, string name)
    {
        if (name.Length == 0) throw new OpError("MISSING_ARG", "name is required");
        var manager = Manager(job);
        return manager.HasLayerState(name) ? manager : throw new OpError("LAYERSTATE_NOT_FOUND", $"no saved layer state named '{name}'");
    }

    [Op("inspect.layerstates.list", "List the saved layer states")]
    static object List(Job job, bool includeHidden = true, bool includeXref = true)
    {
        var manager = Manager(job);
        System.Collections.ArrayList? names = null;
        Annotations.Must("LAYERSTATE_LIST_FAILED", () => names = manager.GetLayerStateNames(includeHidden, includeXref));
        var states = (names ?? throw new OpError("LAYERSTATE_LIST_FAILED", "the layer state dictionary cannot be listed")).Cast<string>().Select(name => new
        {
            name,
            description = manager.GetLayerStateDescription(name),
            layer_count = manager.GetLayerStateLayers(name, false).Count,
            masked_properties = Named((int)manager.GetLayerStateMask(name)),
            has_viewport_data = manager.LayerStateHasViewportData(name),
            is_dependent = IsDependent(manager.UnmanagedObject, name)
        }).ToArray();
        return new { layer_states = states, count = states.Length };
    }

    [Op("write.layerstate.save", "Save the current layer settings under a name", Writes = true)]
    static object Save(Job job, string name = "", string? description = null, [Description("properties to save: on, frozen, locked, plot, new_viewport, color, linetype, lineweight, plotstyle, current_viewport, transparency, all; default all")] string[]? mask = null, bool overwrite = true)
    {
        if (name.Length == 0) throw new OpError("MISSING_ARG", "name is required");
        var bits = Bits(mask ?? [], [.. Masks, ("all", Everything)], "mask");
        if (bits == 0) bits = Everything;
        var manager = Manager(job);
        var existed = manager.HasLayerState(name);
        if (existed && !overwrite) throw new OpError("LAYERSTATE_EXISTS", $"layer state '{name}' already exists and overwrite is off");
        Annotations.Must("LAYERSTATE_SAVE_FAILED", () => manager.SaveLayerState(name, (LayerStateMasks)bits, ObjectId.Null));
        string? failed = null;
        if (description is not null)
            try { manager.SetLayerStateDescription(name, description); }
            catch (Autodesk.AutoCAD.Runtime.Exception e) { failed = $"SetLayerStateDescription failed: {e.ErrorStatus}"; }
        var report = new Dictionary<string, object?> { ["saved"] = true, ["name"] = name, ["overwritten"] = existed, ["mask"] = Named(bits), ["layer_count"] = manager.GetLayerStateLayers(name, false).Count };
        return description is null ? report : report.With(new { description, description_error = failed });
    }

    [Op("write.layerstate.restore", "Apply a saved layer state to the layers", Writes = true)]
    static object Apply(Job job, string name = "", [Description("for layers missing from the state: do_nothing, turn_off, freeze; and restore_as_overrides")] string[]? restoreFlags = null)
    {
        var manager = Saved(job, name);
        var flagged = restoreFlags is { Length: > 0 };
        var flags = Bits(restoreFlags ?? [], RestoreFlags, "restore_flags");
        var status = (Autodesk.AutoCAD.Runtime.ErrorStatus)(flagged
            ? Restore(manager.UnmanagedObject, name, ObjectId.Null, flags, IntPtr.Zero)
            : Restore(manager.UnmanagedObject, name));
        if (status != Autodesk.AutoCAD.Runtime.ErrorStatus.OK) throw new OpError("LAYERSTATE_RESTORE_FAILED", $"restore '{name}' failed: {status}");
        return new { restored = true, name, restore_flags_applied = flagged };
    }

    [Op("write.layerstate.delete", "Delete a saved layer state", Writes = true)]
    static object Delete(Job job, string name = "")
    {
        var manager = Saved(job, name);
        Annotations.Must("LAYERSTATE_DELETE_FAILED", () => manager.DeleteLayerState(name));
        return new { deleted = true, name };
    }
}
