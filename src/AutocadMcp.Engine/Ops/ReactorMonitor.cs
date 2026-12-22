using System.Runtime.InteropServices;
using Autodesk.AutoCAD.Runtime;

namespace AutocadMcp.Engine.Ops;

sealed record Remembered(string Key, int Argument, object Before, Func<nint, object> Read);

sealed record Callback(int Slot, string Count, params Remembered[] Last)
{
    public Func<nint[], bool> When { get; init; } = _ => true;
}

sealed unsafe class ReactorMonitor(string reactorClass, Func<nint> publisher, int addSlot, int removeSlot, params Callback[] callbacks)
{
    const int Slots = 128, ClassSlot = 1, Room = 64;
    delegate nint Native(nint self, nint a, nint b, nint c, nint d, nint e);

    readonly Dictionary<string, object> seen = [];
    readonly List<Native> alive = [];
    nint reactor;

    public bool Attached { get; private set; }
    public object this[string key] => seen[key];
    public IReadOnlyDictionary<string, object> Seen => seen;

    public void Reset()
    {
        foreach (var c in callbacks)
        {
            seen[c.Count] = 0;
            foreach (var last in c.Last) seen[last.Key] = last.Before;
        }
    }

    public bool Attach() => Switch(true, addSlot);
    public bool Detach() => Switch(false, removeSlot);

    bool Switch(bool on, int slot)
    {
        if (seen.Count == 0) Reset();
        if (Attached == on) return false;
        if (reactor == 0) reactor = Build();
        var to = publisher();
        (*(delegate* unmanaged<nint, nint, void>**)to)[slot](to, reactor);
        Attached = on;
        return true;
    }

    nint Build()
    {
        var table = (nint*)NativeMemory.Alloc(Slots, (nuint)sizeof(nint));
        var idle = Pointer((_, _, _, _, _, _) => 0);
        for (var i = 0; i < Slots; i++) table[i] = idle;
        var type = RxProperty.Class(reactorClass).UnmanagedObject;
        table[ClassSlot] = Pointer((_, _, _, _, _, _) => type);
        foreach (var slot in callbacks.GroupBy(c => c.Slot))
        {
            Callback[] all = [.. slot];
            table[slot.Key] = Pointer((self, a, b, c, d, e) => Note(all, [self, a, b, c, d, e]));
        }
        var made = (nint*)NativeMemory.AllocZeroed(Room);
        *made = (nint)table;
        return (nint)made;
    }

    nint Pointer(Native code)
    {
        alive.Add(code);
        return Marshal.GetFunctionPointerForDelegate(code);
    }

    nint Note(Callback[] all, nint[] arguments)
    {
        foreach (var c in all)
        {
            if (!c.When(arguments)) continue;
            seen[c.Count] = (int)seen[c.Count] + 1;
            foreach (var last in c.Last) seen[last.Key] = last.Read(arguments[last.Argument]);
        }
        return 0;
    }
}
