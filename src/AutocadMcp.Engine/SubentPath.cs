using System.Runtime.InteropServices;
using Autodesk.AutoCAD.DatabaseServices;

namespace AutocadMcp.Engine;

[StructLayout(LayoutKind.Sequential)]
readonly record struct NativeArray(nint First, int Room, int Count, long Growth = 8)
{
    public static unsafe T[] Read<T>(nint at) where T : unmanaged
    {
        var kept = *(NativeArray*)at;
        return new ReadOnlySpan<T>((void*)kept.First, kept.Count).ToArray();
    }
}

sealed class SubentPath : IDisposable
{
    const int Room = 128;

    [DllImport(Libraries.Acdb, EntryPoint = "??0AcDbFullSubentPath@@QEAA@VAcDbObjectId@@I_J@Z")] static extern nint Make(nint at, ObjectId entity, uint kind, long marker);
    [DllImport(Libraries.Acdb, EntryPoint = "??1AcDbFullSubentPath@@QEAA@XZ")] static extern void Free(nint at);

    public SubentPath(ObjectId entity = default, SubentityType kind = SubentityType.Null, long marker = 0) => Make(At, entity, (uint)kind, marker);

    public nint At { get; } = Marshal.AllocHGlobal(Room);

    public ObjectId[] Entities => NativeArray.Read<ObjectId>(At);

    public void Dispose()
    {
        Free(At);
        Marshal.FreeHGlobal(At);
    }
}
