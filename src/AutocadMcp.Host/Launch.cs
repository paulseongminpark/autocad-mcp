using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace AutocadMcp.Host;

sealed unsafe partial class Launch : IDisposable
{
    const uint NoWindow = 0x08000000, ExtendedStartup = 0x00080000, Inherited = 1, EndsWithUs = 0x2000, Everything = 0x10000000;
    const int UseHandles = 0x100, ExtendedLimits = 9;
    const nint HandleList = 0x00020002, JobList = 0x0002000D;
    static readonly string? unseen = Desktop("autocad-mcp", 0, 0, 0, Everything, 0) == 0 ? null : "autocad-mcp";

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

    [StructLayout(LayoutKind.Sequential, Size = 144)]
    struct Limits { public long ProcessTime, JobTime; public uint Flags; }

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

    [LibraryImport("kernel32", EntryPoint = "CreateJobObjectW", SetLastError = true)]
    private static partial SafeFileHandle Job(nint security, nint name);

    [LibraryImport("kernel32", EntryPoint = "SetInformationJobObject", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Limit(SafeFileHandle job, int kind, Limits* limits, int size);

    [LibraryImport("user32", EntryPoint = "CreateDesktopW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint Desktop(string name, nint device, nint mode, uint flags, uint access, nint security);

    [LibraryImport("kernel32", EntryPoint = "CloseHandle")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Close(nint handle);

    [LibraryImport("kernel32", EntryPoint = "GetNamedPipeServerProcessId", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ServerOf(SafePipeHandle pipe, out int process);

    readonly SafeFileHandle job;

    public Process Process { get; }

    Launch(Process process, SafeFileHandle job) => (Process, this.job) = (process, job);

    public static Process? Behind(SafePipeHandle pipe)
    {
        try { return ServerOf(pipe, out var id) ? Process.GetProcessById(id) : null; }
        catch (ArgumentException) { return null; }
    }

    public static Launch Start(string program, IEnumerable<string> arguments, string folder, SafeFileHandle output)
    {
        var job = Job(0, 0);
        try
        {
            Set(job, EndsWithUs);
            return new(Start(program, arguments, folder, output, job), job);
        }
        catch
        {
            job.Dispose();
            throw;
        }
    }

    static Process Start(string program, IEnumerable<string> arguments, string folder, SafeFileHandle output, SafeFileHandle job)
    {
        using var silence = File.OpenHandle("NUL", FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Inheritable);
        var handles = stackalloc nint[] { silence.DangerousGetHandle(), output.DangerousGetHandle(), job.DangerousGetHandle() };
        nuint size = 0;
        Prepare(null, 2, 0, &size);
        var list = NativeMemory.Alloc(size);
        try
        {
            Check(Prepare(list, 2, 0, &size));
            Check(Mark(handles[1], Inherited, Inherited));
            Check(Set(list, 0, HandleList, handles, (nuint)(2 * sizeof(nint)), 0, 0));
            Check(Set(list, 0, JobList, handles + 2, (nuint)sizeof(nint), 0, 0));
            Made made;
            fixed (char* desktop = unseen, line = string.Join(' ', arguments.Prepend(program).Select(a => $"\"{a}\"")) + '\0')
            {
                var startup = new Startup { Size = sizeof(Startup), Desktop = (nint)desktop, Flags = UseHandles, Input = handles[0], Output = handles[1], Error = handles[1], Attributes = list };
                Check(Create(program, line, 0, 0, true, NoWindow | ExtendedStartup, 0, folder, &startup, &made));
            }
            try
            {
                var process = Process.GetProcessById(made.ProcessId);
                _ = process.SafeHandle;
                return process;
            }
            finally { Close(made.Thread); Close(made.Process); }
        }
        finally
        {
            Mark(handles[1], Inherited, 0);
            Release(list);
            NativeMemory.Free(list);
        }
    }

    public void LetGo() => Set(job, 0);

    public void Dispose()
    {
        job.Dispose();
        Process.Dispose();
    }

    static void Set(SafeFileHandle job, uint flags)
    {
        var limits = new Limits { Flags = flags };
        Check(Limit(job, ExtendedLimits, &limits, sizeof(Limits)));
    }

    static void Check(bool done)
    {
        if (!done) throw new Win32Exception();
    }
}
