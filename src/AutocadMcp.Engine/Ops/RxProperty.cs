using System.Globalization;
using System.Runtime.InteropServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;

namespace AutocadMcp.Engine.Ops;

[StructLayout(LayoutKind.Sequential)]
record struct RxValue(nint Type, long First, long Second = 0, long Third = 0)
{
    public RxValue(nint type, double first, double second = 0, double third = 0)
        : this(type, BitConverter.DoubleToInt64Bits(first), BitConverter.DoubleToInt64Bits(second), BitConverter.DoubleToInt64Bits(third)) { }
}

readonly unsafe record struct RxProperty(nint Pointer)
{
    const string Core = Libraries.Acdb;
    const ErrorStatus EditorAccepted = (ErrorStatus)5100;
    static readonly RXClass Base = Class("AcRxProperty");

    public string Name => new(name(Pointer));
    public string TypeName => new(className(type(Pointer)));
    public bool IsReadOnly(DBObject? on) => isReadOnly(Pointer, on?.UnmanagedObject ?? 0) != 0;

    public string[] Attributes
    {
        get
        {
            var all = attributes(Pointer);
            return [.. Enumerable.Range(0, count(all)).Select(i => RXObject.Create(getAt(all, i), false).GetRXClass().Name)];
        }
    }

    public string? Text(DBObject on)
    {
        var box = newBoxedValueOnHeap(empty());
        using var owner = RXObject.Create(box, true);
        var value = unbox(box);
        if (getValue(Pointer, on.UnmanagedObject, value) != 0) return null;
        if (TypeName == "AcDbObjectId") return new ObjectId((nint)value->First) is { IsNull: false } id ? id.Handle.ToString() : "0";
        var text = new char[Math.Max(toString(value, null, 0, 0) + 1, 1)];
        fixed (char* start = text) toString(value, start, text.Length, 0);
        return new string(text).TrimEnd('\0');
    }

    public (ErrorStatus Status, string? Fault) Set(DBObject on, string text)
    {
        fixed (char* characters = text)
        {
            var wide = stackalloc long[6] { (long)(0x80000000u | (uint)text.Length) << 32, (long)characters, 0, text.Length + 1, 0, 0 };
            var kind = type(Pointer);
            RxValue value;
            switch (TypeName)
            {
                case "AcString": value = new(kind, (long)wide); break;
                case "double" when Number(text, out var n): value = new(kind, n); break;
                case "int" when int.TryParse(text, CultureInfo.InvariantCulture, out var n): value = new(kind, n); break;
                case "bool" when Flag(text) is { } flag: value = new(kind, flag ? 1L : 0L); break;
                case "AcGePoint3d" when text.Split(',') is [var a, var b, var c] && Number(a, out var x) && Number(b, out var y) && Number(c, out var z): value = new(kind, x, y, z); break;
                case "double" or "int": return (ErrorStatus.InvalidInput, $"value '{text}' is not a valid {TypeName}");
                case "bool": return (ErrorStatus.InvalidInput, $"value '{text}' is not a valid bool (use true/false/1/0)");
                case "AcGePoint3d": return (ErrorStatus.InvalidInput, $"value '{text}' is not a valid 'x,y,z' point");
                default: return (ErrorStatus.NotImplementedYet, "");
            }
            var status = setValue(Pointer, on.UnmanagedObject, &value);
            return (status == EditorAccepted ? ErrorStatus.OK : status, null);
        }
    }

    static bool Number(string text, out double value) => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    static bool? Flag(string text) => text.ToLowerInvariant() switch { "true" or "1" or "yes" => true, "false" or "0" or "no" => false, _ => null };

    public static string Text(string value, out string typeName)
    {
        fixed (char* characters = value)
        {
            var kind = textType();
            var boxed = new RxValue(kind, (long)characters);
            typeName = new(className(kind));
            var text = new char[toString(&boxed, null, 0, 0) + 1];
            fixed (char* start = text) toString(&boxed, start, text.Length, 0);
            return new string(text).TrimEnd('\0');
        }
    }

    public static RXClass Class(string name) => SystemObjects.ClassDictionary.Contains(name) && SystemObjects.ClassDictionary.At(name) is RXClass found ? found
        : throw new OpError("CLASS_NOT_RESOLVED", $"no class named '{name}' is registered");

    public static (RxProperty[] Properties, int Members) Declared(RXClass owner)
    {
        var all = members(owner.UnmanagedObject);
        if (all == null) return ([], 0);
        var found = new nint[((delegate* unmanaged<void*, int>)(*all)[1])(all)];
        for (var i = 0; i < found.Length; i++) found[i] = ((delegate* unmanaged<void*, int, nint>)(*all)[2])(all, i);
        return (OnlyProperties(found), found.Length);
    }

    public static (RxProperty[] Properties, int Members) On(DBObject on, bool promoted = false)
    {
        var found = new List<nint>();
        var each = newMemberIterator(theEngine(), on.UnmanagedObject, promoted ? promotingContext(theEngine()) : 0);
        for (; ((delegate* unmanaged<void*, byte>)(*each)[1])(each) == 0; ((delegate* unmanaged<void*, byte>)(*each)[2])(each))
            found.Add(((delegate* unmanaged<void*, nint>)(*each)[3])(each));
        ((delegate* unmanaged<void*, int, void*>)(*each)[0])(each, 1);
        return (OnlyProperties(found), found.Count);
    }

    public static RxProperty? Find(RXClass owner, string name)
    {
        for (var c = owner; c is not null; c = c.MyParent)
            foreach (var p in Declared(c).Properties)
                if (p.Name == name) return p;
        return null;
    }

    public static bool HasEngine => theEngine() != 0;

    static RxProperty[] OnlyProperties(IEnumerable<nint> all) => [.. all.Where(m => RXObject.Create(m, false).GetRXClass().IsDerivedFrom(Base)).Select(m => new RxProperty(m))];

    [DllImport(Core, EntryPoint = "?members@AcRxClass@@QEBAPEAVAcRxMemberCollection@@XZ")] static extern void*** members(nint owner);
    [DllImport(Core, EntryPoint = "?name@AcRxClass@@QEBAPEB_WXZ")] static extern char* className(nint type);
    [DllImport(Core, EntryPoint = "?name@AcRxMember@@QEBAPEB_WXZ")] static extern char* name(nint member);
    [DllImport(Core, EntryPoint = "?type@AcRxMember@@QEBAAEBVAcRxValueType@@XZ")] static extern nint type(nint member);
    [DllImport(Core, EntryPoint = "?attributes@AcRxMember@@QEBAAEBVAcRxAttributeCollection@@XZ")] static extern nint attributes(nint member);
    [DllImport(Core, EntryPoint = "?count@AcRxAttributeCollection@@QEBAHXZ")] static extern int count(nint attributes);
    [DllImport(Core, EntryPoint = "?getAt@AcRxAttributeCollection@@QEBAPEBVAcRxAttribute@@H@Z")] static extern nint getAt(nint attributes, int index);
    [DllImport(Core, EntryPoint = "?isReadOnly@AcRxPropertyBase@@QEBA_NPEBVAcRxObject@@@Z")] static extern byte isReadOnly(nint property, nint on);
    [DllImport(Core, EntryPoint = "?getValue@AcRxProperty@@QEBA?AW4ErrorStatus@Acad@@PEBVAcRxObject@@AEAVAcRxValue@@@Z")] static extern ErrorStatus getValue(nint property, nint on, RxValue* value);
    [DllImport(Core, EntryPoint = "?setValue@AcRxProperty@@QEBA?AW4ErrorStatus@Acad@@PEAVAcRxObject@@AEBVAcRxValue@@@Z")] static extern ErrorStatus setValue(nint property, nint on, RxValue* value);
    [DllImport(Core, EntryPoint = "?empty@AcRxValue@@SAAEBV1@XZ")] static extern RxValue* empty();
    [DllImport(Core, EntryPoint = "?newBoxedValueOnHeap@AcRxBoxedValue@@SAPEAV1@AEBVAcRxValue@@@Z")] static extern nint newBoxedValueOnHeap(RxValue* value);
    [DllImport(Core, EntryPoint = "?unbox@AcRxValue@@SAPEAV1@PEAVAcRxObject@@@Z")] static extern RxValue* unbox(nint box);
    [DllImport(Core, EntryPoint = "?toString@AcRxValue@@QEBAHPEA_W_KW4StringFormat@AcRxValueType@@@Z")] static extern int toString(RxValue* value, char* buffer, long size, int format);
    [DllImport(Core, EntryPoint = "?value@?$Desc@PEB_W@AcRxValueType@@SAAEBV2@XZ")] static extern nint textType();
    [DllImport(Core, EntryPoint = "?theEngine@AcRxMemberQueryEngine@@SAPEAV1@XZ")] static extern nint theEngine();
    [DllImport(Core, EntryPoint = "?promotingContext@AcRxMemberQueryEngine@@QEAAPEBVAcRxPromotingQueryContext@@XZ")] static extern nint promotingContext(nint engine);
    [DllImport(Core, EntryPoint = "?newMemberIterator@AcRxMemberQueryEngine@@QEBAPEAVAcRxMemberIterator@@PEBVAcRxObject@@PEBVAcRxMemberQueryContext@@@Z")] static extern void*** newMemberIterator(nint engine, nint on, nint context);
}
