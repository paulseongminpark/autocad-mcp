using Autodesk.AutoCAD.ApplicationServices.Core;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;

namespace AutocadMcp.Engine;

sealed class Sight : IDisposable
{
    readonly Editor editor = Application.DocumentManager.MdiActiveDocument.Editor;
    ViewTableRecord? shown;
    int power;

    public static int Power(double size) => (int)Math.Round(Math.Log10(size));

    public void Show(int height)
    {
        if (shown is not null && height == power) return;
        shown ??= editor.GetCurrentView();
        using var near = new ViewTableRecord { Height = Math.Pow(10, height), Width = Math.Pow(10, height), IsPaperspaceView = shown.IsPaperspaceView };
        editor.SetCurrentView(near);
        power = height;
    }

    public void Dispose()
    {
        if (shown is null) return;
        editor.SetCurrentView(shown);
        shown.Dispose();
    }
}
