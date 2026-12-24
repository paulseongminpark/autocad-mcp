using System.Diagnostics;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;

namespace AutocadMcp.Compare;

sealed class Closings : IDisposable
{
    static readonly (string Type, string Name)[] AutocadsOwn = [("AutocadMcp.Engine.Drawing", "Open"), ("AutocadMcp.Engine.Commands", "EndOne")];

    readonly Document document;
    readonly Dictionary<Database, string> changed = [];
    readonly List<string> left = [];

    public Closings(Document document)
    {
        this.document = document;
        Database.DatabaseConstructed += Made;
        document.CommandEnded += Ended;
    }

    public IReadOnlyCollection<string> Left => left;

    public void Dispose()
    {
        Database.DatabaseConstructed -= Made;
        document.CommandEnded -= Ended;
    }

    void Made(object? sender, EventArgs e)
    {
        var db = (Database)sender!;
        db.ObjectAppended += (_, o) => Changed(db, o.DBObject, "added");
        db.ObjectModified += (_, o) => Changed(db, o.DBObject, "changed");
        db.ObjectErased += (_, o) => Changed(db, o.DBObject, "erased");
        db.DatabaseToBeDestroyed += (_, _) => { if (changed.Remove(db, out var last)) left.Add($"{Path.GetFileName(db.Filename)} {last}"); };
    }

    void Changed(Database db, DBObject what, string how)
    {
        if (changed.ContainsKey(db) || !new StackTrace().GetFrames().Any(frame => frame.GetMethod() is { DeclaringType.FullName: { } type, Name: var name } && AutocadsOwn.Contains((type, name))))
            changed[db] = $"{what.GetRXClass().Name} {how}";
    }

    void Ended(object? sender, CommandEventArgs e) => changed.Clear();
}
