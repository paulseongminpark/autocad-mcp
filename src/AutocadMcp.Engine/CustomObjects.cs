using System.Runtime.InteropServices;
using Autodesk.AutoCAD.ApplicationServices.Core;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;

namespace AutocadMcp.Engine;

public static unsafe class CustomObjects
{
    public const string ProbeName = "AutocadMcpProbe", RecordName = "AutocadMcpRecord", ProtocolName = "AutocadMcpProbeProtocol";
    const string Module = "AutocadMcp.Objects.dbx";
    const DllImportSearchPath AlreadyLoaded = DllImportSearchPath.System32;

    public static string ModulePath { get; } = Path.Combine(Path.GetDirectoryName(typeof(CustomObjects).Assembly.Location)!, Module);

    public static RXClass Probe => Find(ProbeName)!;
    public static RXClass Record => Find(RecordName)!;
    public static RXClass Protocol => Find(ProtocolName)!;

    public static bool Registered(string name) => SystemObjects.ClassDictionary.Contains(name);

    public static RXClass? Find(string name)
    {
        if (!Registered(name) && name.StartsWith("AutocadMcp")) Load();
        return Registered(name) ? (RXClass)SystemObjects.ClassDictionary.At(name) : null;
    }

    public static void Load()
    {
        if (Problem() is { } problem) throw problem;
    }

    public static bool TryLoad() => Problem() is null;

    static OpError? Problem()
    {
        if (Registered(ProbeName)) return null;
        if (!File.Exists(ModulePath)) return new("OBJECTS_MODULE_MISSING", $"this engine has no custom objects: {ModulePath} does not exist. It is C++, built by src/AutocadMcp.Objects/build.ps1 with the ObjectARX SDK of AutoCAD 2027");
        try { LoadTrusted(); return null; }
        catch (InvalidOperationException) { return new("OBJECTS_MODULE_REFUSED", $"AutoCAD cannot load {ModulePath}; it is broken or was built for another AutoCAD version"); }
    }

    static void LoadTrusted()
    {
        const string setting = "TRUSTEDPATHS";
        var folder = Path.GetDirectoryName(ModulePath);
        var others = string.Join(';', ((string)Application.GetSystemVariable(setting)).Split(';').Where(path => !path.Equals(folder, StringComparison.OrdinalIgnoreCase)));
        Application.SetSystemVariable(setting, $"{others};{folder}");
        try { SystemObjects.DynamicLinker.LoadModule(ModulePath, false, false); }
        finally { Application.SetSystemVariable(setting, others); }
    }

    public static bool IsProbe(RXObject on) => on.GetRXClass().Name == ProbeName;

    public static int Count(Job job)
    {
        var probe = Probe;
        return job.ModelSpace().Cast<ObjectId>().Count(id => id.ObjectClass == probe);
    }

    public static Entity CreateProbe(Point3d center, double size) => Create<Entity>(Probe, made => SetProbe(made, center, size));

    public static DBObject CreateRecord(short value) => Create<DBObject>(Record, made => SetRecord(made, value));

    static T Create<T>(RXClass of, Action<T> fill) where T : DBObject
    {
        var made = (T)of.Create();
        try { fill(made); return made; }
        catch { made.Dispose(); throw; }
    }

    public static (Point3d Center, double Size) ReadProbe(DBObject on)
    {
        Point3d center;
        double size;
        Interop.Check(autocadMcpGetProbe(on.UnmanagedObject, &center, &size));
        return (center, size);
    }

    public static short ReadRecord(DBObject on)
    {
        short value;
        Interop.Check(autocadMcpGetRecord(on.UnmanagedObject, &value));
        return value;
    }

    public static void SetProbe(DBObject on, Point3d center, double size) => Interop.Check(autocadMcpSetProbe(on.UnmanagedObject, &center, size));

    public static void SetRecord(DBObject on, short value) => Interop.Check(autocadMcpSetRecord(on.UnmanagedObject, value));

    [DllImport(Module), DefaultDllImportSearchPaths(AlreadyLoaded)] static extern int autocadMcpGetProbe(nint on, Point3d* center, double* size);
    [DllImport(Module), DefaultDllImportSearchPaths(AlreadyLoaded)] static extern int autocadMcpSetProbe(nint on, Point3d* center, double size);
    [DllImport(Module), DefaultDllImportSearchPaths(AlreadyLoaded)] static extern int autocadMcpGetRecord(nint on, short* value);
    [DllImport(Module), DefaultDllImportSearchPaths(AlreadyLoaded)] static extern int autocadMcpSetRecord(nint on, short value);
}
