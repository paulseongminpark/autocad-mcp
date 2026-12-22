using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace AutocadMcp.Host;

static unsafe partial class Launch
{
    const uint NoWindow = 0x08000000, ExtendedStartup = 0x00080000, Inherited = 1;
    const int UseHandles = 0x100;
    const nint HandleList = 0x00020002;

    [StructLayout(LayoutKind.Sequential)]
    struct Startup
    {
        public int Size;
        public nint Reserved, Desktop, Title;
        public int X, Y, Width, Height, Columns, Rows, Fill, Flags;
        public short Show, ReservedSize;
        public nint ReservedBytes, Input, Output, Error;
        public void* Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Made { public nint Process, Thread; public int ProcessId, ThreadId; }

    [LibraryImport("kernel32", EntryPoint = "CreateProcessW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Create(string program, char* line, nint processSecurity, nint threadSecurity, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint flags, nint environment, string folder, Startup* startup, Made* made);

    [LibraryImport("kernel32", EntryPoint = "InitializeProcThreadAttributeList", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Prepare(void* list, int count, int flags, nuint* size);

    [LibraryImport("kernel32", EntryPoint = "UpdateProcThreadAttribute", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Set(void* list, uint flags, nint attribute, void* value, nuint size, nint previous, nint returned);

    [LibraryImport("kernel32", EntryPoint = "DeleteProcThreadAttributeList")]
    private static partial void Release(void* list);

    [LibraryImport("kernel32", EntryPoint = "SetHandleInformation", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Mark(nint handle, uint which, uint how);

    [LibraryImport("kernel32", EntryPoint = "CloseHandle")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Close(nint handle);

    [LibraryImport("kernel32", EntryPoint = "GetNamedPipeServerProcessId", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ServerOf(SafePipeHandle pipe, out int process);

    public static Process? Behind(SafePipeHandle pipe)
    {
        try { return ServerOf(pipe, out var id) ? Process.GetProcessById(id) : null; }
        catch (ArgumentException) { return null; }
    }

    public static Process Start(string program, IEnumerable<string> arguments, string folder, SafeFileHandle output)
    {
        using var silence = File.OpenHandle("NUL", FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Inheritable);
        var handles = stackalloc nint[] { silence.DangerousGetHandle(), output.DangerousGetHandle() };
        nuint size = 0;
        Prepare(null, 1, 0, &size);
        var list = NativeMemory.Alloc(size);
        try
        {
            Check(Prepare(list, 1, 0, &size));
            Check(Mark(handles[1], Inherited, Inherited));
            Check(Set(list, 0, HandleList, handles, (nuint)(2 * sizeof(nint)), 0, 0));
            var startup = new Startup { Size = sizeof(Startup), Flags = UseHandles, Input = handles[0], Output = handles[1], Error = handles[1], Attributes = list };
            Made made;
            fixed (char* line = string.Join(' ', arguments.Prepend(program).Select(a => $"\"{a}\"")) + '\0')
                Check(Create(program, line, 0, 0, true, NoWindow | ExtendedStartup, 0, folder, &startup, &made));
            try { return Process.GetProcessById(made.ProcessId); }
            finally { Close(made.Thread); Close(made.Process); }
        }
        finally
        {
            Mark(handles[1], Inherited, 0);
            Release(list);
            NativeMemory.Free(list);
        }
    }

    static void Check(bool done)
    {
        if (!done) throw new Win32Exception();
    }
}
