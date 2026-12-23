using Autodesk.AutoCAD.DatabaseServices;

namespace AutocadMcp.Engine;

sealed class Scratch(Database db, Followers? followers) : IDisposable
{
    public Database Db => db;

    public static implicit operator Database(Scratch scratch) => scratch.Db;

    public void Dispose()
    {
        using (db) Commands.Finish(followers);
    }
}
