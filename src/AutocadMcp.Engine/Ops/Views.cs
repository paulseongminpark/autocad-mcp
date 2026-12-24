using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace AutocadMcp.Engine.Ops;

static class Views
{
    [Op("write.ucs.create", "Create a named UCS, or change only the given properties of an existing one", Writes = true)]
    static object Ucs(Job job, string name, Point3d? origin = null, Vector3d? xAxis = null, Vector3d? yAxis = null) =>
        Tables.Upsert<UcsTableRecord>(job, job.Db.UcsTableId, name, "ucs_after", (ucs, _) =>
        {
            if (origin is { } o) ucs.Origin = o;
            if (xAxis is { } x) ucs.XAxis = x;
            if (yAxis is { } y) ucs.YAxis = y;
            if (ucs.XAxis.CrossProduct(ucs.YAxis).IsZeroLength()) throw new OpError("INVALID_ARGUMENT", "x_axis and y_axis must be two directions that are not parallel");
        });

    [Op("write.view.create", "Create a named view, or change only the given properties of an existing one", Writes = true)]
    static object View(Job job, string name, Point2d? center = null, double? height = null, double? width = null, Point3d? target = null, Vector3d? viewDirection = null, double? twist = null,
        double? lensLength = null, bool? perspectiveEnabled = null, double? frontClipDistance = null, bool? frontClipEnabled = null, double? backClipDistance = null, bool? backClipEnabled = null) =>
        Tables.Upsert<ViewTableRecord>(job, job.Db.ViewTableId, name, "views_after", (view, created) =>
        {
            Aim(view, center ?? (created ? Middle(job) : null), height, width, target, viewDirection, twist);
            if (lensLength is { } lens) view.LensLength = lens;
            if (perspectiveEnabled is { } perspective) view.PerspectiveEnabled = perspective;
            if (frontClipDistance is { } front) view.FrontClipDistance = front;
            if (frontClipEnabled is { } clipsFront) view.FrontClipEnabled = clipsFront;
            if (backClipDistance is { } back) view.BackClipDistance = back;
            if (backClipEnabled is { } clipsBack) view.BackClipEnabled = clipsBack;
        });

    [Op("write.vport.create", "Create a named model viewport configuration, or change only the given properties of an existing one", Writes = true)]
    static object Viewport(Job job, string name, Point2d? lowerLeft = null, Point2d? upperRight = null, Point2d? center = null, double? height = null, double? width = null, Point3d? target = null, Vector3d? viewDirection = null, double? twist = null,
        bool? ucsFollowMode = null, short? circleSides = null, bool? gridEnabled = null, bool? snapEnabled = null, double? snapAngle = null, bool? ucsPerViewport = null) =>
        Tables.Upsert<ViewportTableRecord>(job, job.Db.ViewportTableId, name, "vports_after", (viewport, created) =>
        {
            if (lowerLeft is { } low) viewport.LowerLeftCorner = low;
            if (upperRight is { } high) viewport.UpperRightCorner = high;
            Aim(viewport, center ?? (created ? Middle(job) : null), height, width, target, viewDirection, twist);
            if (ucsFollowMode is { } follows) viewport.UcsFollowMode = follows;
            if (circleSides is { } sides) viewport.CircleSides = sides;
            if (gridEnabled is { } grid) viewport.GridEnabled = grid;
            if (snapEnabled is { } snap) viewport.SnapEnabled = snap;
            if (snapAngle is { } angle) viewport.SnapAngle = angle;
            if (ucsPerViewport is { } own) viewport.UcsSavedWithViewport = own;
            if (circleSides is not null && !created) viewport.Height = viewport.Height;
            if (created && Wireframe(job) is { IsNull: false } style) viewport.VisualStyleId = style;
        });

    static ObjectId Wireframe(Job job) => job.Open<DBDictionary>(job.Db.VisualStyleDictionaryId) is var styles && styles.Contains("2dWireframe") ? styles.GetAt("2dWireframe") : ObjectId.Null;

    static Point2d? Middle(Job job)
    {
        if (job.Host != "side_database" || Tables.Find(job, job.Db.ViewportTableId, "*Active") is not { IsNull: false } id) return null;
        var active = job.Open<ViewportTableRecord>(id);
        return new(active.Width / 2, active.Height / 2);
    }

    static void Aim(AbstractViewTableRecord view, Point2d? center, double? height, double? width, Point3d? target, Vector3d? direction, double? twist)
    {
        if (center is { } c) view.CenterPoint = c;
        if (height is { } h) view.Height = Entities.Positive(h, "height");
        if (width is { } w) view.Width = Entities.Positive(w, "width");
        if (target is { } t) view.Target = t;
        if (direction is { } d) view.ViewDirection = d;
        if (twist is { } a) view.ViewTwist = a;
    }
}
