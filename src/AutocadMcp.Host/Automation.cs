using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace AutocadMcp.Host;

[GeneratedComInterface, Guid("00020400-0000-0000-C000-000000000046")]
public unsafe partial interface IDispatch
{
    void GetTypeInfoCount(out uint count);
    void GetTypeInfo(uint which, uint locale, out nint info);
    [PreserveSig] int GetIDsOfNames(in Guid zero, char** names, uint count, uint locale, int* ids);
    [PreserveSig] int Invoke(int id, in Guid zero, uint locale, ushort kind, DispatchArguments* arguments, ComVariant* result, DispatchFault* fault, uint* wrong);
}

public unsafe struct DispatchArguments
{
    public ComVariant* Values;
    public int* Names;
    public int Count, NameCount;
}

public struct DispatchFault
{
    public ushort Code, Reserved;
    public nint Source, Description, HelpFile;
    public uint HelpContext;
    public nint Reserved2, Fill;
    public int Result;
}

public sealed unsafe partial class Automation : IDisposable
{
    const ushort Call = 1, Read = 2;
    const int Rejected = unchecked((int)0x80010001), RetryLater = unchecked((int)0x8001010A), Faulted = unchecked((int)0x80020009);
    static readonly TimeSpan Patience = TimeSpan.FromSeconds(20), Pause = TimeSpan.FromMilliseconds(200);
    static readonly StrategyBasedComWrappers wrappers = new();

    readonly IDispatch target;

    static Automation() => KeepApartment(out _);

    Automation(nint pointer) => target = (IDispatch)wrappers.GetOrCreateObjectForComInstance(pointer, CreateObjectFlags.UniqueInstance);

    public static Automation? Running(string program)
    {
        if (ClassOf(program, out var id) < 0 || ActiveOf(in id, 0, out var found) < 0) return null;
        try { return new(found); }
        finally { Marshal.Release(found); }
    }

    public object? Get(string name) => Invoke(name, Read);

    public object? Do(string name, params string[] given) => Invoke(name, Call, given);

    object? Invoke(string name, ushort kind, params string[] given)
    {
        for (var waited = Stopwatch.StartNew(); ; Thread.Sleep(Pause))
        {
            var code = Once(name, kind, given, out var result, out var fault);
            if (code >= 0) return Taken(result);
            if (code is not (Rejected or RetryLater) || waited.Elapsed > Patience) throw new COMException(Told(fault, name, code), code == Faulted && fault.Result != 0 ? fault.Result : code);
        }
    }

    int Once(string name, ushort kind, string[] given, out ComVariant result, out DispatchFault fault)
    {
        (result, fault) = (default, default);
        var none = Guid.Empty;
        int id;
        fixed (char* letters = name)
            if (target.GetIDsOfNames(in none, &letters, 1, 0, &id) is < 0 and var unknown) return unknown;
        var values = stackalloc ComVariant[given.Length];
        for (var i = 0; i < given.Length; i++) values[given.Length - 1 - i] = ComVariant.Create(given[i]);
        var arguments = new DispatchArguments { Values = values, Count = given.Length };
        fixed (ComVariant* answer = &result)
        fixed (DispatchFault* wrong = &fault)
        {
            var code = target.Invoke(id, in none, 0, kind, &arguments, answer, wrong, null);
            for (var i = 0; i < given.Length; i++) values[i].Dispose();
            return code;
        }
    }

    static object? Taken(ComVariant value)
    {
        using (value)
            return value.VarType switch
            {
                VarEnum.VT_EMPTY or VarEnum.VT_NULL => null,
                VarEnum.VT_BSTR => value.As<string>(),
                VarEnum.VT_BOOL => value.As<bool>(),
                VarEnum.VT_I2 => (int)value.As<short>(),
                VarEnum.VT_I4 => value.As<int>(),
                VarEnum.VT_DISPATCH => value.GetRawDataRef<nint>() is var pointer and not 0 ? new Automation(pointer) : null,
                var other => throw new NotSupportedException($"automation answered with {other}")
            };
    }

    static string Told(DispatchFault fault, string name, int code)
    {
        var text = fault.Description == 0 ? "" : Marshal.PtrToStringBSTR(fault.Description);
        foreach (var held in (nint[])[fault.Source, fault.Description, fault.HelpFile]) Marshal.FreeBSTR(held);
        return text.Length > 0 ? text : $"{name} failed with 0x{code:X8}";
    }

    public void Dispose() => ((ComObject)(object)target).FinalRelease();

    [LibraryImport("ole32", EntryPoint = "CLSIDFromString", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int ClassOf(string program, out Guid id);

    [LibraryImport("oleaut32", EntryPoint = "GetActiveObject")]
    private static partial int ActiveOf(in Guid id, nint reserved, out nint found);

    [LibraryImport("ole32", EntryPoint = "CoIncrementMTAUsage")]
    private static partial int KeepApartment(out nint cookie);
}
