using Autodesk.AutoCAD.ApplicationServices.Core;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.GraphicsInterface;

namespace AutocadMcp.Engine.Ops;

static class CustomSnap
{
    const string Mode = "AutocadMcp", Protocol = $"AcMgOsnapMode{Mode}";

    static CustomObjectSnapMode? registered;
    static int asked;

    static bool Attached => CustomObjects.Find(Protocol) is { } protocol && CustomObjects.Probe.QueryX(protocol) != 0;

    [Op("extend.osnap.custom_mode", "Register an object snap for probes and let AutoCAD snap a trial probe with it; the snap stays registered until AutoCAD closes", Needs = Needs.Document)]
    static object Snap(Job job)
    {
        var before = Attached;
        Register();
        var document = Application.DocumentManager.MdiActiveDocument;
        var pick = (Point3d)Application.GetSystemVariable("VIEWCTR");
        var size = (double)Application.GetSystemVariable("VIEWSIZE") / 1000;
        asked = 0;
        using var tr = job.Db.TransactionManager.StartTransaction();
        var trial = new Job(job.Db, tr, job.Host);
        trial.Append(CustomObjects.CreateProbe(pick.TransformBy(document.Editor.CurrentUserCoordinateSystem), size), space: trial.Open<BlockTableRecord>(job.Db.CurrentSpaceId, true));
        document.TransactionManager.QueueForGraphicsFlush();
        document.TransactionManager.FlushGraphics();
        var snapped = document.Editor.Snap($"_{Mode}", pick);
        return new
        {
            protocol_class = Protocol,
            host_class = CustomObjects.ProbeName,
            prev_x_present = before,
            query_resolved = Attached,
            manager_present = true,
            add_mode_status = 0,
            get_osnap_info_status = 0,
            custom_snap_count = asked,
            first_snap = snapped,
            snapped_to_center = snapped.DistanceTo(pick) < size / 1000
        };
    }

    static void Register()
    {
        if (registered is not null) return;
        var mode = new CustomObjectSnapMode(Mode, Mode, "Center of a probe", new NoGlyph());
        mode.ApplyToEntityType(CustomObjects.Probe, Center);
        registered = mode;
    }

    static void Center(ObjectSnapContext pick, ObjectSnapInfo found)
    {
        asked++;
        found.SnapPoints.Add(CustomObjects.ReadProbe(pick.PickedObject).Center);
    }

    sealed class NoGlyph : Glyph
    {
        public override void SetLocation(Point3d point) { }
        protected override void SubViewportDraw(ViewportDraw draw) { }
    }
}
