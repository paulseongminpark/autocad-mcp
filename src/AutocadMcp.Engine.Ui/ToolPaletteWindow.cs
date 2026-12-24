using System.Runtime.InteropServices;

namespace AutocadMcp.Engine.Ui;

static unsafe class ToolPaletteWindow
{
    const string Ui = "AcTcUi.dll";

    [DllImport("AcTc.dll", EntryPoint = "?AcTcInitialize@@YAHXZ")] public static extern bool InitializeCatalogs();
    [DllImport(Ui, EntryPoint = "?AcTcUiInitialize@@YAXXZ")] public static extern void InitializeUi();
    [DllImport(Ui, EntryPoint = "?AcTcUiGetManager@@YAPEAVCAcTcUiManager@@XZ")] public static extern nint Manager();
    [DllImport(Ui, EntryPoint = "?AcTcUiGetToolPaletteWindow@@YAPEAVCAcTcUiToolPaletteSet@@XZ")] public static extern nint Main();
    [DllImport(Ui, EntryPoint = "?ShowToolPaletteWindow@CAcTcUiManager@@QEAAHH@Z")] public static extern bool ShowMain(nint manager, bool show);
    [DllImport(Ui, EntryPoint = "?IsToolPaletteWindowVisible@CAcTcUiManager@@QEBAHXZ")] public static extern bool MainIsVisible(nint manager);
    [DllImport(Ui, EntryPoint = "?CreatePalette@CAcTcUiManager@@QEAAPEAVCAcTcUiToolPalette@@PEB_WK@Z", CharSet = CharSet.Unicode)] public static extern nint CreatePalette(nint manager, string name, uint flags);

    [DllImport(Ui, EntryPoint = "??0CAcTcUiScheme@@QEAA@PEAVAcTcScheme@@@Z")] static extern nint ConstructScheme(nint memory, nint data);
    [DllImport(Ui, EntryPoint = "??1CAcTcUiScheme@@UEAA@XZ")] static extern void DestroyScheme(nint scheme);
    [DllImport(Ui, EntryPoint = "?AddScheme@CAcTcUiManager@@QEAAHPEAVCAcTcUiScheme@@@Z")] static extern int AddScheme(nint manager, nint scheme);
    [DllImport(Ui, EntryPoint = "?RemoveScheme@CAcTcUiManager@@QEAAHPEAVCAcTcUiScheme@@@Z")] static extern bool RemoveScheme(nint manager, nint scheme);
    [DllImport(Ui, EntryPoint = "?GetSchemeCount@CAcTcUiManager@@QEAAHXZ")] public static extern int SchemeCount(nint manager);
    [DllImport(Ui, EntryPoint = "?CreatePaletteSet@CAcTcUiScheme@@QEAAPEAVCAcTcUiToolPaletteSet@@PEB_W@Z", CharSet = CharSet.Unicode)] public static extern nint CreateSet(nint scheme, string name);
    [DllImport(Ui, EntryPoint = "?GetPaletteSet@CAcTcUiScheme@@QEAAPEAVCAcTcUiToolPaletteSet@@XZ")] public static extern nint SetOf(nint scheme);
    [DllImport(Ui, EntryPoint = "?Unload@CAcTcUiScheme@@QEAAHXZ")] public static extern bool Unload(nint scheme);
    [DllImport(Ui, EntryPoint = "?Refresh@CAcTcUiScheme@@QEAAHW4RefreshScope@1@@Z")] public static extern bool Refresh(nint scheme, int scope);
    [DllImport(Ui, EntryPoint = "?Show@CAcTcUiScheme@@QEAAHW4ShowOption@1@_J@Z")] public static extern bool ShowState(nint scheme, int option, nint key);
    [DllImport(Ui, EntryPoint = "?Import@CAcTcUiScheme@@QEAAHPEB_W@Z", CharSet = CharSet.Unicode)] public static extern bool Import(nint scheme, string file);
    [DllImport(Ui, EntryPoint = "?Export@CAcTcUiScheme@@QEAAHPEB_WPEBV?$CTypedPtrArray@VCPtrArray@@PEAVCAcTcUiToolPalette@@@@@Z", CharSet = CharSet.Unicode)] static extern bool Export(nint scheme, string file, PointerArray* palettes);

    [DllImport(Ui, EntryPoint = "?FindPalette@CAcTcUiScheme@@QEBAHAEBU_GUID@@PEAPEAVCAcTcUiToolPalette@@@Z")] static extern bool Find(nint scheme, in Guid id, nint* palette);

    [DllImport(Ui, EntryPoint = "?GetScheme@CAcTcUiToolPaletteSet@@QEBAPEAVCAcTcUiScheme@@XZ")] public static extern nint SchemeOf(nint set);
    [DllImport(Ui, EntryPoint = "?Show@CAcTcUiToolPaletteSet@@QEAAHH@Z")] public static extern bool Show(nint set, bool show);
    [DllImport(Ui, EntryPoint = "?InsertPalette@CAcTcUiToolPaletteSet@@QEAAHHPEAVCAdUiPalette@@@Z")] public static extern int Insert(nint set, int index, nint palette);
    [DllImport(Ui, EntryPoint = "?RemovePalette@CAcTcUiToolPaletteSet@@QEAAHPEAVCAdUiPalette@@@Z")] public static extern bool Remove(nint set, nint palette);
    [DllImport(Ui, EntryPoint = "?FindPalette@CAcTcUiToolPaletteSet@@QEBAPEAVCAcTcUiToolPalette@@PEB_WPEAPEAVCAcTcUiToolPaletteGroup@@H@Z", CharSet = CharSet.Unicode)] static extern nint Find(nint set, string name, nint* group, bool onlyActiveGroup);
    [DllImport(Ui, EntryPoint = "?SetActivePalette@CAcTcUiToolPaletteSet@@QEAAHPEAVCAdUiPalette@@@Z")] public static extern bool Activate(nint set, nint palette);
    [DllImport(Ui, EntryPoint = "?GetToolPaletteGroup@CAcTcUiToolPaletteSet@@QEAAPEAVCAcTcUiToolPaletteGroup@@H@Z")] public static extern nint RootGroup(nint set, bool create);
    [DllImport(Ui, EntryPoint = "?GetAllPalettesGroup@CAcTcUiToolPaletteSet@@QEAAPEAVCAcTcUiToolPaletteGroup@@XZ")] public static extern nint AllPalettes(nint set);
    [DllImport(Ui, EntryPoint = "?GetActivePaletteGroup@CAcTcUiToolPaletteSet@@QEAAPEAVCAcTcUiToolPaletteGroup@@XZ")] public static extern nint ActiveGroup(nint set);
    [DllImport(Ui, EntryPoint = "?SetActivePaletteGroup@CAcTcUiToolPaletteSet@@QEAAHPEAVCAcTcUiToolPaletteGroup@@@Z")] public static extern bool ActivateGroup(nint set, nint group);

    [DllImport(Ui, EntryPoint = "??0CAcTcUiToolPaletteGroup@@QEAA@XZ")] static extern nint ConstructGroup(nint memory);
    [DllImport(Ui, EntryPoint = "?SetName@CAcTcUiToolPaletteGroup@@QEAAHPEB_W@Z", CharSet = CharSet.Unicode)] static extern bool NameGroup(nint group, string name);
    [DllImport(Ui, EntryPoint = "?SetDescription@CAcTcUiToolPaletteGroup@@QEAAHPEB_W@Z", CharSet = CharSet.Unicode)] static extern bool DescribeGroup(nint group, string text);
    [DllImport(Ui, EntryPoint = "?GetName@CAcTcUiToolPaletteGroup@@QEBA?AV?$CStringT@_WV?$StrTraitMFC_DLL@_WV?$ChTraitsCRT@_W@ATL@@@@@ATL@@XZ")] static extern nint GroupName(nint group, nint* text);
    [DllImport(Ui, EntryPoint = "?GetDescription@CAcTcUiToolPaletteGroup@@QEBA?AV?$CStringT@_WV?$StrTraitMFC_DLL@_WV?$ChTraitsCRT@_W@ATL@@@@@ATL@@XZ")] static extern nint GroupDescription(nint group, nint* text);
    [DllImport(Ui, EntryPoint = "?GetItemCount@CAcTcUiToolPaletteGroup@@QEBAHXZ")] static extern int ItemCount(nint group);
    [DllImport(Ui, EntryPoint = "?IsItemPalette@CAcTcUiToolPaletteGroup@@QEBAHH@Z")] static extern bool ItemIsPalette(nint group, int index);
    [DllImport(Ui, EntryPoint = "?GetItem@CAcTcUiToolPaletteGroup@@QEBAHHAEAPEAV1@@Z")] static extern bool GroupAt(nint group, int index, nint* item);
    [DllImport(Ui, EntryPoint = "?GetItem@CAcTcUiToolPaletteGroup@@QEBAHHAEAPEAVCAcTcUiToolPalette@@@Z")] static extern bool PaletteAt(nint group, int index, nint* item);
    [DllImport(Ui, EntryPoint = "?AddItem@CAcTcUiToolPaletteGroup@@QEAAHPEAVCAcTcUiToolPalette@@@Z")] public static extern int AddPalette(nint group, nint palette);
    [DllImport(Ui, EntryPoint = "?AddItem@CAcTcUiToolPaletteGroup@@QEAAHPEAV1@@Z")] static extern int AddGroup(nint group, nint child);
    [DllImport(Ui, EntryPoint = "?DeleteItem@CAcTcUiToolPaletteGroup@@QEAAHPEAV1@@Z")] public static extern bool DeleteGroup(nint group, nint child);

    [DllImport(Libraries.Adui, EntryPoint = "?GetPaletteCount@CAdUiPaletteSet@@QEAAHXZ")] static extern int PaletteCount(nint set);
    [DllImport(Libraries.Adui, EntryPoint = "?GetPalette@CAdUiPaletteSet@@QEAAPEAVCAdUiPalette@@H@Z")] static extern nint PaletteAt(nint set, int index);
    [DllImport(Libraries.Adui, EntryPoint = "?GetName@CAdUiPalette@@QEAA?AV?$CStringT@_WV?$StrTraitMFC_DLL@_WV?$ChTraitsCRT@_W@ATL@@@@@ATL@@XZ")] static extern nint PaletteName(nint palette, nint* text);

    [StructLayout(LayoutKind.Sequential)]
    struct PointerArray { public nint Table; public nint* Items; public long Count, Capacity, Growth; }

    public static nint NewScheme(nint data)
    {
        var scheme = ConstructScheme((nint)NativeMemory.AllocZeroed(16), data);
        AddScheme(Manager(), scheme);
        return scheme;
    }

    public static void DeleteScheme(nint scheme)
    {
        RemoveScheme(Manager(), scheme);
        DestroyScheme(scheme);
        NativeMemory.Free((void*)scheme);
    }

    public static nint NewGroup(nint parent, string name, string description)
    {
        var group = ConstructGroup((nint)NativeMemory.AllocZeroed(16));
        NameGroup(group, name);
        DescribeGroup(group, description);
        AddGroup(parent, group);
        return group;
    }

    public static bool Export(nint scheme, string file, nint[] palettes)
    {
        fixed (nint* items = palettes)
        {
            var array = new PointerArray { Items = items, Count = palettes.Length, Capacity = palettes.Length };
            return Export(scheme, file, palettes.Length == 0 ? null : &array);
        }
    }

    public static nint Find(nint set, string palette) => Find(set, palette, null, false);

    public static nint Find(nint set, Guid id)
    {
        nint palette;
        return Find(SchemeOf(set), id, &palette) ? palette : 0;
    }

    public static string[] Palettes(nint set) => [.. Enumerable.Range(0, PaletteCount(set)).Select(i => Name(PaletteAt(set, i)))];

    public static string Name(nint palette)
    {
        nint text;
        PaletteName(palette, &text);
        return Text(text);
    }

    public static string NameOfGroup(nint group)
    {
        nint text;
        GroupName(group, &text);
        return Text(text);
    }

    public static string DescriptionOfGroup(nint group)
    {
        nint text;
        GroupDescription(group, &text);
        return Text(text);
    }

    public static nint[] Groups(nint group) => [.. Enumerable.Range(0, ItemCount(group)).Where(i => !ItemIsPalette(group, i)).Select(i => { nint item; GroupAt(group, i, &item); return item; })];

    public static string[] PalettesInGroup(nint group) => [.. Enumerable.Range(0, ItemCount(group)).Where(i => ItemIsPalette(group, i)).Select(i => { nint item; PaletteAt(group, i, &item); return Name(item); })];

    public static void Delete(nint palette) => ((delegate* unmanaged<nint, uint, nint>)(*(nint**)palette)[1])(palette, 1);

    static string Text(nint text)
    {
        var data = text - 24;
        var copy = new string((char*)text);
        if (Interlocked.Decrement(ref *(int*)(data + 16)) > 0) return copy;
        var owner = *(nint**)data;
        ((delegate* unmanaged<nint, nint, void>)(*(nint**)owner)[1])((nint)owner, data);
        return copy;
    }
}
