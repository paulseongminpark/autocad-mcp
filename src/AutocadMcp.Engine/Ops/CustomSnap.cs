using Autodesk.AutoCAD.ApplicationServices.Core;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.GraphicsInterface;

namespace AutocadMcp.Engine.Ops;

static class CustomSnap
{
    const string Mode = "AutocadMcp";

    sealed class NoGlyph : Glyph
    {
        public override void SetLocation(Point3d point) { }
        protected override void SubViewportDraw(ViewportDraw draw) { }
    }

    [Op("extend.osnap.custom_mode", "Register an object snap for probes, let AutoCAD snap a trial probe with it, and remove it", Needs = Needs.Document)]
    static object Run(Job job)
    {
        var document = Application.DocumentManager.MdiActiveDocument;
        var editor = document.Editor;
        using var view = editor.GetCurrentView();
        var middle = view.CenterPoint;
        var center = new Point3d(middle.X, middle.Y, 0).TransformBy(Matrix3d.Displacement(view.Target.GetAsVector()) * Matrix3d.Rotation(-view.ViewTwist, view.ViewDirection, Point3d.Origin) * Matrix3d.PlaneToWorld(view.ViewDirection));
        var size = view.Height / 10;
        var host = CustomObjects.Probe;
        var protocol = $"AcMgOsnapMode{Mode}";
        var asked = 0;
        using var mode = new CustomObjectSnapMode(Mode, Mode, "probe center", new NoGlyph());
        mode.ApplyToEntityType(host, (pick, found) => { asked++; found.SnapPoints.Add(CustomObjects.ReadProbe(pick.PickedObject).Center); });
        try
        {
            using var tr = job.Db.TransactionManager.StartTransaction();
            var trial = new Job(job.Db, tr, job.Host);
            trial.Append(CustomObjects.CreateProbe(center, size), space: trial.Open<BlockTableRecord>(job.Db.CurrentSpaceId, true));
            document.TransactionManager.QueueForGraphicsFlush();
            document.TransactionManager.FlushGraphics();
            var snapped = editor.Snap($"_{Mode}", center + Vector3d.XAxis * size);
            return new { protocol_class = protocol, host_class = host.Name, asked, snapped, center };
        }
        finally { mode.RemoveFromEntityType(host); }
    }
}
