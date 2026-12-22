using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Runtime;
using Autodesk.AutoCAD.Windows;

namespace AutocadMcp.Engine.Ui;

static unsafe class Menus
{
    const string Frame = "AdApplicationFrame.dll";
    const int ByPosition = 0x400;
    const uint FirstId = 0xB700;

    [DllImport("acad.exe", EntryPoint = "?acedGetApplicationFrame@@YAPEAVAdApplicationFrame@@XZ")] static extern nint ApplicationFrame();
    [DllImport(Frame, EntryPoint = "?GetMenuBar@AdApplicationFrame@@QEAAPEAVAdMenuBar@@XZ")] static extern nint MenuBarOf(nint frame);
    [DllImport(Frame, EntryPoint = "?IsMenuBarVisible@AdApplicationFrame@@QEAA_NXZ")] static extern byte IsVisible(nint frame);
    [DllImport(Frame, EntryPoint = "?GetMenuHandle@AdMenuBar@@QEAAPEAUHMENU__@@XZ")] static extern nint HandleOf(nint bar);
    [DllImport(Frame, EntryPoint = "?UpdateMenu@AdMenuBar@@QEAAXXZ")] static extern void Update(nint bar);
    [DllImport(Frame, EntryPoint = "?RemoveMenuItem@AdMenuBar@@QEAA_NPEAUHMENU__@@I@Z")] static extern byte Remove(nint bar, nint menu, uint id);
    [DllImport(Frame, EntryPoint = "?AddMenuItem@AdMenuBar@@QEAA_NPEAUHMENU__@@IAEBUtagMENUITEMINFOW@@P6A_NI@ZPEB_W@Z", CharSet = CharSet.Unicode)]
    static extern byte Add(nint bar, nint menu, uint position, in Line line, delegate* unmanaged<uint, byte> chosen, string help);

    [DllImport("user32.dll")] static extern int GetMenuItemCount(nint menu);
    [DllImport("user32.dll")] static extern uint GetMenuItemID(nint menu, int position);
    [DllImport("user32.dll")] static extern nint GetSubMenu(nint menu, int position);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetMenuStringW(nint menu, uint item, char* text, int size, int flags);

    [StructLayout(LayoutKind.Sequential)]
    struct Line { public uint Size, Mask, Type, State, Id; public nint SubMenu, Checked, Unchecked, Data, Text; public uint Length; public nint Picture; }

    sealed record Added(uint Id, nint Menu, Choice Choice);
    sealed record Context(ContextMenuExtension Menu, RXClass? For, Choice[] Choices);

    static readonly Shelf<Added> Items = new("menu item");
    static readonly Shelf<Context> Contexts = new("shortcut menu");

    static nint Bar => MenuBarOf(ApplicationFrame()) is not 0 and var bar && HandleOf(bar) != 0 ? bar
        : throw new OpError("NO_MENU_BAR", "the classic menu bar is hidden; show it with editor.menu.menubar_get show = true");

    [Op("editor.menu.menubar_get", "Read the classic menu bar, one of its menus, and how often the user chose the items made here; can also show or hide the bar", Needs = Needs.Window)]
    static object Get(Job job, [Description("title of a menu to list; empty lists the titles")] string menu = "", [Description("true shows the menu bar and false hides it (MENUBAR)")] bool? show = null)
    {
        var before = Convert.ToInt32(Application.GetSystemVariable("MENUBAR"));
        if (show is { } on) Application.SetSystemVariable("MENUBAR", (short)(on ? 1 : 0));
        var bar = MenuBarOf(ApplicationFrame());
        var handle = bar == 0 ? 0 : HandleOf(bar);
        return new
        {
            present = handle != 0, visible = IsVisible(ApplicationFrame()) != 0, menubar_before = before, menubar = Application.GetSystemVariable("MENUBAR"),
            menus = handle == 0 ? [] : Titles(handle), items = menu.Length == 0 ? null : Titles(Named(HandleOf(Bar), menu)),
            made_here = Items.All.Values.Select(i => i.Choice)
        };
    }

    [Op("editor.menu.add_item", "Add an item to the classic menu bar or one of its menus; a choice is only counted", Needs = Needs.Window)]
    static object AddItem(Job job, string text, [Description("title of the menu to put it in; empty puts it on the bar")] string menu = "", [Description("position; -1 puts it last")] int index = -1,
        [Description("text for the status line")] string help = "", [Description("true removes the item made here")] bool remove = false)
    {
        var bar = Bar;
        if (remove)
        {
            var old = Items.Take(text);
            var gone = Remove(bar, old.Menu, old.Id) != 0;
            Update(bar);
            return new { removed = text, done = gone, menus = Titles(HandleOf(bar)) };
        }
        var target = menu.Length == 0 ? HandleOf(bar) : Named(HandleOf(bar), menu);
        var item = Items.Add(text, () => new(FreeId(HandleOf(bar)), target, new(text)));
        var place = index < 0 ? GetMenuItemCount(target) : Math.Min(index, GetMenuItemCount(target));
        fixed (char* label = text)
        {
            var line = new Line { Size = (uint)sizeof(Line), Mask = 0x42, Id = item.Id, Text = (nint)label, Length = (uint)text.Length };
            if (Add(bar, target, (uint)place, line, &Chosen, help) == 0)
            {
                Items.Take(text);
                throw new OpError("CREATE_FAILED", $"AutoCAD did not add the menu item '{text}'");
            }
        }
        Update(bar);
        return new { text, menu, index = place, id = item.Id, items = Titles(target) };
    }

    [Op("editor.menu.context", "Add lines to the shortcut menu of the drawing area or of one kind of object; a choice is only counted", Needs = Needs.Window)]
    static object AddContext(Job job, [Description("title of the submenu, and the name to remove it by")] string title, string[]? items = null,
        [Description("class name such as AcDbLine to show it only when such an object is selected; empty shows it when nothing is selected")] string objectClass = "", [Description("true removes the shortcut menu made here")] bool remove = false)
    {
        if (remove)
        {
            var old = Contexts.Take(title);
            if (old.For is null) Application.RemoveDefaultContextMenuExtension(old.Menu); else Application.RemoveObjectContextMenuExtension(old.For, old.Menu);
            old.Menu.Dispose();
        }
        else if (items is { Length: > 0 })
        {
            var kind = objectClass.Length == 0 ? null : SystemObjects.ClassDictionary.Contains(objectClass) ? (RXClass)SystemObjects.ClassDictionary[objectClass]
                : throw new OpError("INVALID_ARGUMENT", $"object_class: AutoCAD has no class '{objectClass}'");
            var made = Contexts.Add(title, () => new(new ContextMenuExtension { Title = title }, kind, Choice.From(items)));
            foreach (var choice in made.Choices)
            {
                var line = new MenuItem(choice.Text);
                line.Click += (_, _) => choice.Choose();
                made.Menu.MenuItems.Add(line);
            }
            if (kind is null) Application.AddDefaultContextMenuExtension(made.Menu); else Application.AddObjectContextMenuExtension(kind, made.Menu);
        }
        return new { shortcut_menus = Contexts.All.Select(c => new { title = c.Key, object_class = c.Value.For?.Name, items = c.Value.Choices }) };
    }

    [UnmanagedCallersOnly]
    static byte Chosen(uint id)
    {
        Items.All.Values.FirstOrDefault(i => i.Id == id)?.Choice.Choose();
        return 1;
    }

    static string Title(nint menu, int position)
    {
        var text = stackalloc char[256];
        return new string(text, 0, GetMenuStringW(menu, (uint)position, text, 256, ByPosition));
    }

    static IEnumerable<int> Places(nint menu) => Enumerable.Range(0, Math.Max(0, GetMenuItemCount(menu)));

    static string[] Titles(nint menu) => [.. Places(menu).Select(i => Title(menu, i))];

    static nint Named(nint bar, string title) => Places(bar).Where(i => Plain(Title(bar, i)) == Plain(title)).Select(i => GetSubMenu(bar, i)).FirstOrDefault(m => m != 0) is not 0 and var menu ? menu
        : throw new OpError("NOT_FOUND", $"no menu is titled '{title}'; there are {string.Join(", ", Titles(bar).Where(t => t.Length > 0))}");

    static string Plain(string title) => Regex.Replace(title, @"\(&?\w\)$|&", "").Trim();

    static uint FreeId(nint menu)
    {
        var used = Ids(menu).ToHashSet();
        for (var id = FirstId; ; id++) if (!used.Contains(id)) return id;
    }

    static IEnumerable<uint> Ids(nint menu) => Places(menu).SelectMany(i => GetSubMenu(menu, i) is not 0 and var sub ? Ids(sub) : [GetMenuItemID(menu, i)]);
}
