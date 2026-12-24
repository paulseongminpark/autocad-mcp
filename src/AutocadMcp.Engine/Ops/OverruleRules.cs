using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.GraphicsInterface;
using Autodesk.AutoCAD.Runtime;

namespace AutocadMcp.Engine.Ops;

static class Fired
{
    public static Dictionary<string, int> Calls { get; } = [];
    public static void Note([CallerMemberName] string method = "") => CollectionsMarshal.GetValueRefOrAddDefault(Calls, method, out _)++;
}

interface IRule
{
    void Add(RXClass target);
    void Remove(RXClass target);
}

sealed record ManagedRule(Overrule Overrule) : IRule
{
    public void Add(RXClass target) => Overrule.AddOverrule(target, Overrule, true);
    public void Remove(RXClass target) => Overrule.RemoveOverrule(target, Overrule);
}

sealed class CountedObject : ObjectOverrule
{
    public override void Open(DBObject o, OpenMode mode) { Fired.Note(); base.Open(o, mode); }
    public override void Close(DBObject o) { Fired.Note(); base.Close(o); }
    public override void Cancel(DBObject o) { Fired.Note(); base.Cancel(o); }
    public override void Erase(DBObject o, bool erasing) { Fired.Note(); base.Erase(o, erasing); }
    public override DBObject DeepClone(DBObject o, DBObject owner, IdMapping map, bool primary) { Fired.Note(); return base.DeepClone(o, owner, map, primary); }
    public override DBObject WblockClone(DBObject o, RXObject owner, IdMapping map, bool primary) { Fired.Note(); return base.WblockClone(o, owner, map, primary); }
}

sealed class CountedDrawable : DrawableOverrule
{
    public override int SetAttributes(Drawable d, DrawableTraits traits) { Fired.Note(); return base.SetAttributes(d, traits); }
    public override bool WorldDraw(Drawable d, WorldDraw draw) { Fired.Note(); return base.WorldDraw(d, draw); }
    public override void ViewportDraw(Drawable d, ViewportDraw draw) { Fired.Note(); base.ViewportDraw(d, draw); }
    public override int ViewportDrawLogicalFlags(Drawable d, ViewportDraw draw) { Fired.Note(); return base.ViewportDrawLogicalFlags(d, draw); }
}

sealed class CountedGeometry : GeometryOverrule
{
    public override Extents3d GetGeomExtents(Entity e) { Fired.Note(); return base.GetGeomExtents(e); }
    public override void IntersectWith(Entity e, Entity other, Intersect type, Point3dCollection points, IntPtr marker, IntPtr otherMarker) { Fired.Note(); base.IntersectWith(e, other, type, points, marker, otherMarker); }
    public override void IntersectWith(Entity e, Entity other, Intersect type, Plane plane, Point3dCollection points, IntPtr marker, IntPtr otherMarker) { Fired.Note(); base.IntersectWith(e, other, type, plane, points, marker, otherMarker); }
}

sealed class CountedTransform : TransformOverrule
{
    public override void TransformBy(Entity e, Matrix3d by) { Fired.Note(); base.TransformBy(e, by); }
    public override Entity GetTransformedCopy(Entity e, Matrix3d by) { Fired.Note(); return base.GetTransformedCopy(e, by); }
    public override void Explode(Entity e, DBObjectCollection parts) { Fired.Note(); base.Explode(e, parts); }
    public override bool CloneMeForDragging(Entity e) { Fired.Note(); return base.CloneMeForDragging(e); }
    public override bool HideMeForDragging(Entity e) { Fired.Note(); return base.HideMeForDragging(e); }
}

sealed class CountedOsnap : OsnapOverrule
{
    public override void GetObjectSnapPoints(Entity e, ObjectSnapModes mode, IntPtr marker, Point3d pick, Point3d last, Matrix3d view, Point3dCollection points, IntegerCollection ids) { Fired.Note(); base.GetObjectSnapPoints(e, mode, marker, pick, last, view, points, ids); }
    public override void GetObjectSnapPoints(Entity e, ObjectSnapModes mode, IntPtr marker, Point3d pick, Point3d last, Matrix3d view, Point3dCollection points, IntegerCollection ids, Matrix3d insertion) { Fired.Note(); base.GetObjectSnapPoints(e, mode, marker, pick, last, view, points, ids, insertion); }
    public override bool IsContentSnappable(Entity e) { Fired.Note(); return base.IsContentSnappable(e); }
}

sealed class CountedSubentity : SubentityOverrule
{
    public override void AddSubentPaths(Entity e, FullSubentityPath[] paths) { Fired.Note(); base.AddSubentPaths(e, paths); }
    public override void DeleteSubentPaths(Entity e, FullSubentityPath[] paths) { Fired.Note(); base.DeleteSubentPaths(e, paths); }
    public override void TransformSubentPathsBy(Entity e, FullSubentityPath[] paths, Matrix3d by) { Fired.Note(); base.TransformSubentPathsBy(e, paths, by); }
    public override void GetGripPointsAtSubentPath(Entity e, FullSubentityPath path, GripDataCollection grips, double unit, int size, Vector3d direction, GetGripPointsFlags flags) { Fired.Note(); base.GetGripPointsAtSubentPath(e, path, grips, unit, size, direction, flags); }
    public override void MoveGripPointsAtSubentPaths(Entity e, FullSubentityPath[] paths, GripDataCollection grips, Vector3d offset, MoveGripPointsFlags flags) { Fired.Note(); base.MoveGripPointsAtSubentPaths(e, paths, grips, offset, flags); }
    public override FullSubentityPath[] GetSubentPathsAtGsMarker(Entity e, SubentityType type, IntPtr marker, Point3d pick, Matrix3d view, ObjectId[] stack) { Fired.Note(); return base.GetSubentPathsAtGsMarker(e, type, marker, pick, view, stack); }
    public override IntPtr[] GetGsMarkersAtSubentPath(Entity e, FullSubentityPath path) { Fired.Note(); return base.GetGsMarkersAtSubentPath(e, path); }
    public override Entity SubentPtr(Entity e, FullSubentityPath path) { Fired.Note(); return base.SubentPtr(e, path); }
    public override void OnSubentGripStatusChanged(Entity e, GripStatus status, FullSubentityPath path) { Fired.Note(); base.OnSubentGripStatusChanged(e, status, path); }
    public override Matrix3d GetCompoundObjectTransform(Entity e) { Fired.Note(); return base.GetCompoundObjectTransform(e); }
    public override Extents3d GetSubentPathGeomExtents(Entity e, FullSubentityPath path) { Fired.Note(); return base.GetSubentPathGeomExtents(e, path); }
    public override Guid GetSubentClassId(Entity e, FullSubentityPath path) { Fired.Note(); return base.GetSubentClassId(e, path); }
}

sealed class CountedProperties : PropertiesOverrule
{
    public override void List(Entity e) { Fired.Note(); base.List(e); }
    public override Guid GetClassID(DBObject o) { Fired.Note(); return base.GetClassID(o); }
}

sealed class CountedHighlight : HighlightOverrule
{
    public override void Highlight(Entity e, FullSubentityPath path, bool all) { Fired.Note(); base.Highlight(e, path, all); }
    public override void Unhighlight(Entity e, FullSubentityPath path, bool all) { Fired.Note(); base.Unhighlight(e, path, all); }
}

sealed class CountedHighlightState : HighlightStateOverrule
{
    public override void PushHighlight(Entity e, FullSubentityPath path, HighlightStyle style) { Fired.Note(); base.PushHighlight(e, path, style); }
    public override void PopHighlight(Entity e, FullSubentityPath path) { Fired.Note(); base.PopHighlight(e, path); }
    public override HighlightStyle HighlightState(Entity e, FullSubentityPath path) { Fired.Note(); return base.HighlightState(e, path); }
}

sealed class CountedVisibility : VisibilityOverrule
{
    public override Autodesk.AutoCAD.DatabaseServices.Visibility Visibility(Entity e) { Fired.Note(); return base.Visibility(e); }
    public override void SetVisibility(Entity e, Autodesk.AutoCAD.DatabaseServices.Visibility value, bool nested) { Fired.Note(); base.SetVisibility(e, value, nested); }
}

sealed class CountedGrip : GripOverrule
{
    public override void GetGripPoints(Entity e, GripDataCollection grips, double unit, int size, Vector3d direction, GetGripPointsFlags flags) { Fired.Note(); base.GetGripPoints(e, grips, unit, size, direction, flags); }
    public override void GetGripPoints(Entity e, Point3dCollection points, IntegerCollection snaps, IntegerCollection ids) { Fired.Note(); base.GetGripPoints(e, points, snaps, ids); }
    public override void MoveGripPointsAt(Entity e, GripDataCollection grips, Vector3d offset, MoveGripPointsFlags flags) { Fired.Note(); base.MoveGripPointsAt(e, grips, offset, flags); }
    public override void MoveGripPointsAt(Entity e, IntegerCollection indices, Vector3d offset) { Fired.Note(); base.MoveGripPointsAt(e, indices, offset); }
    public override void GetStretchPoints(Entity e, Point3dCollection points) { Fired.Note(); base.GetStretchPoints(e, points); }
    public override void MoveStretchPointsAt(Entity e, IntegerCollection indices, Vector3d offset) { Fired.Note(); base.MoveStretchPointsAt(e, indices, offset); }
    public override void OnGripStatusChanged(Entity e, GripStatus status) { Fired.Note(); base.OnGripStatusChanged(e, status); }
}

sealed class CountedDimensionStyle : DimensionStyleOverrule
{
    public override ObjectId DimensionStyle(Dimension d) { Fired.Note(); return base.DimensionStyle(d); }
    public override void SetDimensionStyle(Dimension d, ObjectId style) { Fired.Note(); base.SetDimensionStyle(d, style); }
    public override void GetDimstyleData(Dimension d, DimStyleTableRecord style) { Fired.Note(); base.GetDimstyleData(d, style); }
    public override void SetDimstyleData(Dimension d, DimStyleTableRecord style) { Fired.Note(); base.SetDimstyleData(d, style); }
    public override void SetDimstyleData(Dimension d, ObjectId style) { Fired.Note(); base.SetDimstyleData(d, style); }
}

sealed unsafe partial class QueryXRule : IRule
{
    const string Core = Libraries.Acdb;
    const int Slots = 16;
    static readonly nint* Instance = Build();
    static delegate* unmanaged<nint, nint, nint, nint> original;

    static nint* Build()
    {
        var core = NativeLibrary.GetExport(NativeLibrary.Load(Core), "?queryX@AcRxQueryXOverrule@@UEBAPEAVAcRxObject@@PEBV2@PEBVAcRxClass@@@Z");
        var instance = (nint*)NativeMemory.AllocZeroed(64);
        Construct(instance);
        var from = (nint*)instance[0];
        var table = (nint*)NativeMemory.Alloc(Slots, (nuint)sizeof(nint));
        var query = 0;
        while (from[query] != core) if (++query == Slots) throw new OpError("NATIVE_LAYOUT_CHANGED", "AcRxQueryXOverrule::queryX is not in its virtual table");
        for (var i = 0; i <= query; i++) table[i] = from[i];
        original = (delegate* unmanaged<nint, nint, nint, nint>)core;
        table[query - 1] = (nint)(delegate* unmanaged<nint, nint, byte>)&IsApplicable;
        table[query] = (nint)(delegate* unmanaged<nint, nint, nint, nint>)&QueryX;
        instance[0] = (nint)table;
        return instance;
    }

    [UnmanagedCallersOnly]
    static byte IsApplicable(nint self, nint subject) => 1;

    [UnmanagedCallersOnly]
    static nint QueryX(nint self, nint subject, nint protocol)
    {
        Fired.Note();
        return original(self, subject, protocol);
    }

    public void Add(RXClass target) => Check(AddOverrule(target.UnmanagedObject, Instance, 1));
    public void Remove(RXClass target) => Check(RemoveOverrule(target.UnmanagedObject, Instance));

    static void Check(int status)
    {
        if (status != 0) throw new Autodesk.AutoCAD.Runtime.Exception((ErrorStatus)status);
    }

    [LibraryImport(Core, EntryPoint = "??0AcRxQueryXOverrule@@QEAA@XZ")]
    private static partial nint Construct(nint* instance);

    [LibraryImport(Core, EntryPoint = "?addOverrule@AcRxOverrule@@SA?AW4ErrorStatus@Acad@@PEAVAcRxClass@@PEAV1@_N@Z")]
    private static partial int AddOverrule(nint target, nint* rule, byte last);

    [LibraryImport(Core, EntryPoint = "?removeOverrule@AcRxOverrule@@SA?AW4ErrorStatus@Acad@@PEAVAcRxClass@@PEAV1@@Z")]
    private static partial int RemoveOverrule(nint target, nint* rule);
}
