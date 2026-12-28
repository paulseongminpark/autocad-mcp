using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using AutocadMcp.Engine.Ops;
using Application = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace AutocadMcp.Engine;

sealed class Sight : IDisposable
{
    readonly Document document = Application.DocumentManager.MdiActiveDocument;
    ViewTableRecord? shown;

    public static double Pixels => ((Point2d)Application.GetSystemVariable("SCREENSIZE")).Y;

    public static double HeightSavedIn(Database db) => db.OpenAndClose(tr =>
    {
        if (db.TileMode) return ((ViewportTableRecord)tr.GetObject(((ViewportTable)tr.GetObject(db.ViewportTableId, OpenMode.ForRead))["*Active"], OpenMode.ForRead)).Height;
        var paper = ((BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead))[BlockTableRecord.PaperSpace];
        var layout = (Layout)tr.GetObject(((BlockTableRecord)tr.GetObject(paper, OpenMode.ForRead)).LayoutId, OpenMode.ForRead);
        return layout.GetViewports().Cast<ObjectId>().Select(id => ((Viewport)tr.GetObject(id, OpenMode.ForRead)).ViewHeight).FirstOrDefault();
    });

    public void Show(double height)
    {
        InTheDocument(() =>
        {
            shown ??= document.Editor.GetCurrentView();
            using var near = new ViewTableRecord { Height = height, Width = height, IsPaperspaceView = shown.IsPaperspaceView };
            document.Editor.SetCurrentView(near);
        });
    }

    public bool LookAlong(Vector3d direction)
    {
        InTheDocument(() =>
        {
            shown ??= document.Editor.GetCurrentView();
            if (shown.IsPaperspaceView) return;
            using var turned = new ViewTableRecord { Height = shown.Height, Width = shown.Width, ViewDirection = direction };
            document.Editor.SetCurrentView(turned);
        });
        return !shown!.IsPaperspaceView;
    }

    public void Dispose()
    {
        if (shown is null) return;
        InTheDocument(() => document.Editor.SetCurrentView(shown));
        shown.Dispose();
    }

    void InTheDocument(Action act)
    {
        var before = HostApplicationServices.WorkingDatabase;
        HostApplicationServices.WorkingDatabase = document.Database;
        try { act(); }
        finally { HostApplicationServices.WorkingDatabase = before; }
    }
}
