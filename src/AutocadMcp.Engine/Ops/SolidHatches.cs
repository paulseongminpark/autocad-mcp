using System.ComponentModel;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace AutocadMcp.Engine.Ops;

static class SolidHatches
{
    [Op("write.entity.hatch", "Create a solid hatch over one closed polyline loop", Writes = true)]
    static object Solid(Job job, [Description("closed loop of 3 or more points; bulge curves the segment that starts at the point; all points share one z")] Vertex[] vertices, string layer = "")
    {
        if (vertices.Length < 3) throw new OpError("MISSING_ARG", "vertices needs at least 3 points");
        if (vertices.Any(v => v.Z != vertices[0].Z || v.StartWidth != 0 || v.EndWidth != 0))
            throw new OpError("INVALID_ARGUMENT", "hatch vertices must share one z and take no widths");
        var hatch = new Hatch { Associative = false };
        hatch.SetDatabaseDefaults(job.Db);
        hatch.Normal = Vector3d.ZAxis;
        hatch.Elevation = vertices[0].Z;
        hatch.HatchStyle = HatchStyle.Normal;
        Annotations.Must("HATCH_PATTERN_FAILED", () => hatch.SetHatchPattern(HatchPatternType.PreDefined, "SOLID"));
        Annotations.Must("HATCH_LOOP_FAILED", () => hatch.AppendLoop(HatchLoopTypes.External, new Point2dCollection([.. vertices.Select(v => v.Flat)]), new DoubleCollection([.. vertices.Select(v => v.Bulge)])));
        Annotations.Must("HATCH_EVAL_FAILED", () => hatch.EvaluateHatch(false));
        return job.Created(hatch, layer, new { pattern = "SOLID", loop_vertices = vertices.Length });
    }
}
