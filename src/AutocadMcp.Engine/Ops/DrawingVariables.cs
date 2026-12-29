using System.Runtime.InteropServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace AutocadMcp.Engine.Ops;

static class DrawingVariables
{
    extension(Database db)
    {
        public Point3d OwnInsbase()
        {
            var working = HostApplicationServices.WorkingDatabase;
            using var other = Drawing.Empty(false);
            HostApplicationServices.WorkingDatabase = other;
            try { return db.Insbase; }
            finally { HostApplicationServices.WorkingDatabase = working; }
        }

        public bool ShowsWipeoutFrames(bool flag) => WipeoutFrame.IsShown(db.OriginalFileVersion >= DwgVersion.AC1027, db.Variable("WIPEOUTFRAME"), flag);

        public int? Variable(string name)
        {
            using var named = db.NamedObjectsDictionaryId.Read<DBDictionary>();
            using var variables = named.Child<DBDictionary>("AcDbVariableDictionary");
            if (variables?.Contains(name) != true) return null;
            var text = Groups(variables.GetAt(name)).FirstOrDefault(v => v.TypeCode == (short)DxfCode.Text).Value as string;
            return text is null ? null : int.TryParse(text, out var value) ? value : 0;
        }
    }

    public static unsafe TypedValue[] Groups(ObjectId id)
    {
        var name = stackalloc long[2];
        if (acdbGetAdsName(name, id) != 0 || acdbEntGet(name) is not (not 0 and var chain)) return [];
        using var data = ResultBuffer.Create(chain, true);
        return data.AsArray();
    }

    [DllImport(Libraries.Acdb, EntryPoint = "?acdbGetAdsName@@YA?AW4ErrorStatus@Acad@@AEAY01_JVAcDbObjectId@@@Z")] static extern unsafe int acdbGetAdsName(long* name, ObjectId id);
    [DllImport("accore.dll")] static extern unsafe nint acdbEntGet(long* name);
}
