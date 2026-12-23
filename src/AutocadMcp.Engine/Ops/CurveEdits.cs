using System.ComponentModel;
using Autodesk.AutoCAD.DatabaseServices;
using static AutocadMcp.Engine.Ops.Entities;

namespace AutocadMcp.Engine.Ops;

static class CurveEdits
{
    [Op("modify.curve.offset", "Create curves parallel to a curve; the curve stays", Writes = true, Settles = true)]
    static object Offset(Job job, string handle, [Description("Positive makes circles larger; the sign picks the side of open curves")] double distance)
    {
        if (distance == 0) throw new OpError("MISSING_ARG", "distance must not be 0");
        var curve = job.Source<Curve>(handle);
        var handles = job.Place(Try("OFFSET_FAILED", () => curve.GetOffsetCurves(distance)));
        return new { created = true, offset_count = handles.Length, handles, source = handle, distance, modelspace_entities_after = job.ModelSpaceCount };
    }

    [Op("modify.curve.split", "Create the pieces of a curve cut at curve parameters; the curve stays", Writes = true, Settles = true)]
    static object Split(Job job, string handle, [Description("Curve parameters")] double[] @params)
    {
        if (@params.Length == 0) throw new OpError("MISSING_ARG", "params needs at least one curve parameter");
        var curve = job.Source<Curve>(handle);
        var handles = job.Place(Try("SPLIT_FAILED", () => curve.GetSplitCurves(new Autodesk.AutoCAD.Geometry.DoubleCollection([.. @params.Order()]))));
        return new { created = true, segment_count = handles.Length, handles, source = handle, modelspace_entities_after = job.ModelSpaceCount };
    }

    [Op("modify.curve.to_spline", "Create the spline equal to a curve; the curve stays", Writes = true, Settles = true)]
    static object ToSpline(Job job, string handle, string layer = "")
    {
        var curve = job.Source<Curve>(handle);
        var spline = job.Place(Try("TO_SPLINE_FAILED", () => curve.Spline), layer);
        return new { created = true, errorstatus = 0, source = handle, handle = spline, layer, modelspace_entities_after = job.ModelSpaceCount };
    }
}
