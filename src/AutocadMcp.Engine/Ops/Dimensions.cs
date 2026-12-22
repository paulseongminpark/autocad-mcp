using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace AutocadMcp.Engine.Ops;

static class Dimensions
{
    [Op("write.entity.dim.aligned", "Aligned linear dimension", Writes = true)]
    static object Aligned(Job job, Point3d xline1, Point3d xline2, Point3d dimLine, string dimText = "", string layer = "") =>
        job.Created(new AlignedDimension(xline1, xline2, dimLine, dimText, job.Db.Dimstyle), layer);

    [Op("write.entity.dim.rotated", "Rotated linear dimension", Writes = true)]
    static object Rotated(Job job, Point3d xline1, Point3d xline2, Point3d dimLine, double rotation = 0, string dimText = "", string layer = "") =>
        job.Created(new RotatedDimension(rotation, xline1, xline2, dimLine, dimText, job.Db.Dimstyle), layer);

    [Op("write.entity.dim.radial", "Radial dimension", Writes = true)]
    static object Radial(Job job, Point3d center, Point3d chordPoint, double leaderLength = 0, string dimText = "", string layer = "") =>
        job.Created(new RadialDimension(center, chordPoint, leaderLength, dimText, job.Db.Dimstyle), layer);

    [Op("write.entity.dim.diametric", "Diametric dimension", Writes = true)]
    static object Diametric(Job job, Point3d chordPoint, Point3d farChordPoint, double leaderLength = 0, string dimText = "", string layer = "") =>
        job.Created(new DiametricDimension(chordPoint, farChordPoint, leaderLength, dimText, job.Db.Dimstyle), layer);

    [Op("write.entity.dim.angular2line", "Angular dimension between two lines", Writes = true)]
    static object Angular2Line(Job job, [Also("xline1_start")] Point3d xline1Start, [Also("xline1_end")] Point3d xline1End, [Also("xline2_start")] Point3d xline2Start, [Also("xline2_end")] Point3d xline2End, Point3d arcPoint, string dimText = "", string layer = "") =>
        job.Created(new LineAngularDimension2(xline1Start, xline1End, xline2Start, xline2End, arcPoint, dimText, job.Db.Dimstyle), layer);

    [Op("write.entity.dim.angular3pt", "Angular dimension through three points", Writes = true)]
    static object Angular3Point(Job job, Point3d center, Point3d xline1, Point3d xline2, Point3d arcPoint, string dimText = "", string layer = "") =>
        job.Created(new Point3AngularDimension(center, xline1, xline2, arcPoint, dimText, job.Db.Dimstyle), layer);

    [Op("write.entity.dim.ordinate", "Ordinate dimension", Writes = true)]
    static object Ordinate(Job job, Point3d definingPoint, Point3d leaderEndPoint, bool useXAxis = true, string dimText = "", string layer = "") =>
        job.Created(new OrdinateDimension(useXAxis, definingPoint, leaderEndPoint, dimText, job.Db.Dimstyle), layer);

    [Op("write.entity.dim.arc", "Arc-length dimension", Writes = true)]
    static object ArcLength(Job job, Point3d center, Point3d xline1, Point3d xline2, Point3d arcPoint, string dimText = "", string layer = "") =>
        job.Created(new ArcDimension(center, xline1, xline2, arcPoint, dimText, job.Db.Dimstyle), layer);

    [Op("write.entity.dim.radiallarge", "Jogged (large) radial dimension", Writes = true)]
    static object RadialLarge(Job job, Point3d center, Point3d chordPoint, Point3d overrideCenter, Point3d jogPoint, double jogAngle = 0.785398163397448, string dimText = "", string layer = "") =>
        job.Created(new RadialDimensionLarge(center, chordPoint, overrideCenter, jogPoint, jogAngle, dimText, job.Db.Dimstyle), layer);
}
