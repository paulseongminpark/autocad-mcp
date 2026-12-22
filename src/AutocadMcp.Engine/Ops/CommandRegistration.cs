using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Autodesk.AutoCAD.Runtime;

namespace AutocadMcp.Engine.Ops;

static unsafe partial class CommandStack
{
    [LibraryImport("acdb26.dll")] private static partial nint acrxSysRegistry();
    [LibraryImport("acdb26.dll", EntryPoint = "?empty@AcRxResourceInstance@@SAAEBV1@XZ")] private static partial nint NoResources();

    public static readonly nint Pointer = DisposableWrapper.Create(typeof(Dictionary), acrxSysRegistry(), false) is Dictionary registry ? registry.At("ACAD_REGISTERED_COMMANDS").UnmanagedObject : 0;

    static void* Slot(nint self, int index) => (*(void***)self)[index];

    public static int Add(string group, string name, int flags, delegate* unmanaged[Cdecl]<void> run)
    {
        fixed (char* g = group, n = name)
            return ((delegate* unmanaged<nint, char*, char*, char*, int, void*, nint, int, nint, nint, int>)Slot(Pointer, 8))(Pointer, g, n, n, flags, run, 0, -1, NoResources(), 0);
    }

    public static bool Has(string name)
    {
        fixed (char* n = name) return ((delegate* unmanaged<nint, char*, nint>)Slot(Pointer, 10))(Pointer, n) != 0;
    }

    public static int Remove(string group, string name)
    {
        fixed (char* g = group, n = name) return ((delegate* unmanaged<nint, char*, char*, int>)Slot(Pointer, 17))(Pointer, g, n);
    }

    public static int RemoveGroup(string group)
    {
        fixed (char* g = group) return ((delegate* unmanaged<nint, char*, int>)Slot(Pointer, 18))(Pointer, g);
    }

    public static int CountGroups()
    {
        var groups = new HashSet<string>();
        var each = ((delegate* unmanaged<nint, nint>)Slot(Pointer, 9))(Pointer);
        while (((delegate* unmanaged<nint, byte>)Slot(each, 7))(each) == 0)
        {
            groups.Add(new string(((delegate* unmanaged<nint, char*>)Slot(each, 10))(each)));
            ((delegate* unmanaged<nint, byte>)Slot(each, 8))(each);
        }
        ((delegate* unmanaged<nint, uint, nint>)Slot(each, 0))(each, 1);
        return groups.Count;
    }
}

static unsafe partial class CommandRegistration
{
    const string Group = "AUTOCAD_MCP_TRIAL", Command = "AUTOCAD_MCP_NOOP", Symbol = "AUTOCAD_MCP_ADS", Service = "AUTOCAD_MCP_SERVICE", Class = "AutocadMcpRuntimeClass";
    const int SymbolCode = 9017;
    const string Session = "Run the command in the application context instead of the document";

    [LibraryImport("accore.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial int acedDefun(string name, int code);
    [LibraryImport("accore.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial int acedUndef(string name, int code);
    [LibraryImport("accore.dll")] private static partial int acedRegFunc(delegate* unmanaged[Cdecl]<int> run, int code);
    [LibraryImport("accore.dll")] private static partial int acedRetNil();
    [LibraryImport("acdb26.dll", EntryPoint = "?acrxServiceIsRegistered@@YA_NPEB_W@Z", StringMarshalling = StringMarshalling.Utf16)] [return: MarshalAs(UnmanagedType.U1)] private static partial bool IsRegistered(string service);
    [LibraryImport("acdb26.dll", EntryPoint = "?acrxRegisterService@@YAPEAXPEB_W@Z", StringMarshalling = StringMarshalling.Utf16)] private static partial nint Register(string service);
    [LibraryImport("acdb26.dll", EntryPoint = "?newAcRxClass@@YAPEAVAcRxClass@@PEB_W0GP6APEAVAcRxObject@@XZ00@Z", StringMarshalling = StringMarshalling.Utf16)] private static partial nint NewClass(string name, string parent, ushort proxyFlags, nint make, string? dxfName, string? appName);
    [LibraryImport("acdb26.dll", EntryPoint = "?acrxBuildClassHierarchy@@YAXXZ")] private static partial void BuildClassHierarchy();
    [LibraryImport("acdb26.dll", EntryPoint = "?deleteAcRxClass@@YAXPEAVAcRxClass@@@Z")] private static partial void DeleteClass(nint made);
    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial nint GetModuleHandleW(string? name);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])] static void RunCommand() => Autodesk.AutoCAD.ApplicationServices.Core.Application.DocumentManager.MdiActiveDocument.Editor.WriteMessage($"\n{Command}\n");
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])] static int RunSymbol() => acedRetNil();

    [Op("command.register.define", "Register a command, check that AutoCAD finds it and remove it")]
    static object Define(Job job, [Description(Session)] bool session = false) => Cycle(session);

    [Op("editor.command.register", "Register a command, check that AutoCAD finds it and remove it")]
    static object RegisterForEditor(Job job, [Description(Session)] bool session = false) => Cycle(session);

    [Op("module.command.register_auto", "Register a command, check that AutoCAD finds it and remove it")]
    static object RegisterAuto(Job job, [Description(Session)] bool session = false) => Cycle(session);

    [Op("module.command.register_manual", "Register a command, check that AutoCAD finds it and remove it")]
    static object RegisterManual(Job job, [Description(Session)] bool session = false) => Cycle(session);

    static object Cycle(bool session)
    {
        var flags = (int)(CommandFlags.Modal | (session ? CommandFlags.Session : 0));
        CommandStack.Remove(Group, Command);
        var added = CommandStack.Add(Group, Command, flags, &RunCommand);
        var found = CommandStack.Has(Command);
        var removed = CommandStack.Remove(Group, Command);
        CommandStack.RemoveGroup(Group);
        var result = new { group = Group, command = Command, flags, add_status = added, lookup_after_add = found, remove_status = removed, removed_before_return = true, raw_command_agent_surface = false };
        return added == 0 ? result : throw new OpError(((ErrorStatus)added).ToString(), $"AutoCAD did not register {Command}", result);
    }

    [Op("editor.command.unregister", "Remove the command and the group that the register operations use")]
    static object Unregister(Job job) => new { remove_cmd_status = CommandStack.Remove(Group, Command), remove_group_status = CommandStack.RemoveGroup(Group), idempotent = true };

    [Op("module.command.stack_handle", "The command stack of this AutoCAD and how many command groups it holds")]
    static object StackHandle(Job job) => new { stack_ptr = (long)CommandStack.Pointer, stack_present = CommandStack.Pointer != 0, group_count = CommandStack.CountGroups() };

    [Op("module.command.flags", "The flags a command can be registered with")]
    static object Flags(Job job) => new
    {
        read_only = true, api = "accmd-defs.h command flag constants", mutates_command_stack = false, raw_command_agent_surface = false,
        flag_count = Names.Length, flags = Names.Select(f => new { name = "ACRX_CMD_" + f.Name, value = f.Value })
    };

    static readonly (string Name, uint Value)[] Names =
    [
        ("MODAL", 0), ("TRANSPARENT", 1), ("USEPICKSET", 2), ("REDRAW", 4), ("NOPERSPECTIVE", 8),
        ("NOMULTIPLE", 16), ("NOTILEMODE", 32), ("NOPAPERSPACE", 64), ("NOOEM", 256), ("UNDEFINED", 512),
        ("INPROGRESS", 1024), ("DEFUN", 2048), ("LISPASCMD", 4096), ("PGPINIT", 8192), ("NONEWSTACK", 65536),
        ("NOINTERNALLOCK", 131072), ("DOCREADLOCK", 524288), ("DOCEXCLUSIVELOCK", 1048576), ("SESSION", 2097152), ("INTERRUPTIBLE", 4194304),
        ("NOHISTORY", 8388608), ("NO_UNDO_MARKER", 16777216), ("NOBEDIT", 33554432), ("NOACTIONRECORDING", 67108864), ("ACTIONMACRO", 134217728),
        ("RELAXASSOC", 268435456), ("CORE", 536870912), ("NOINFERCONSTRAINT", 1073741824), ("TEMPSHOWDYNDIM", 2147483648), ("INTERNAL", 8388608),
        ("DEPRECATED", 512)
    ];

    [Op("module.ads.register_symbol", "Define an AutoLISP function, bind it to code and remove it")]
    static object RegisterSymbol(Job job)
    {
        acedUndef(Symbol, SymbolCode);
        return Input.Named(new
        {
            symbol = Symbol, function_code = SymbolCode, acedDefun_status = acedDefun(Symbol, SymbolCode), acedRegFunc_status = acedRegFunc(&RunSymbol, SymbolCode),
            acedUndef_status = acedUndef(Symbol, SymbolCode), removed_before_return = true
        });
    }

    [Op("module.class.register_object", "Register a run-time class, look it up by name and remove it")]
    static object RegisterClass(Job job)
    {
        var made = NewClass(Class, "AcRxObject", 0, 0, null, null);
        BuildClassHierarchy();
        var found = SystemObjects.ClassDictionary.Contains(Class) ? (RXClass)SystemObjects.ClassDictionary.At(Class) : null;
        var parent = found?.MyParent.Name;
        DeleteClass(made);
        return new { custom_class = Class, registered = found is not null, parent, removed_before_return = !SystemObjects.ClassDictionary.Contains(Class) };
    }

    [Op("module.register_service", "Register a named service that other modules can look up")]
    static object RegisterService(Job job)
    {
        var before = IsRegistered(Service);
        if (!before) Register(Service);
        return new { service = Service, registered_before = before, registered_after = IsRegistered(Service), service_ptr_present = SystemObjects.ServiceDictionary.Contains(Service), process_lifetime_service = true };
    }

    [Op("module.app.accessor", "The module this engine runs from")]
    static object Accessor(Job job) => new
    {
        hinstance = (long)Marshal.GetHINSTANCE(typeof(Op).Module), module_name = typeof(Op).Assembly.GetName().Name, app_ptr = (long)GetModuleHandleW(null),
        location = typeof(Op).Assembly.Location
    };

    [Op("module.register_mdi", "Whether this engine works with several open drawings")]
    static object RegisterMdi(Job job) => new { registered_at_init = true, api = "managed assemblies are registered as MDI aware by accoremgd.dll", source = typeof(Op).Assembly.Location, host_mode = job.Host };
}
