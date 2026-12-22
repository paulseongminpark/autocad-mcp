using System.ComponentModel;
using Autodesk.AutoCAD.Windows.ToolPalette;
using Native = AutocadMcp.Engine.Ui.ToolPaletteWindow;

namespace AutocadMcp.Engine.Ui;

static class ToolPalettes
{
    const string Ours = "autocad_mcp";
    const string InScheme = "scheme made by editor.toolpalette.scheme_register; empty means AutoCAD's own Tool Palettes window";
    const string IdOrName = "id, or the name when only one item has it";
    const string RemoveOurs = "true removes the one that was made here instead; what the user made is never removed";

    enum Kind { Normal = 1, Flyout = 2, Text = 3, Separator = 4 }
    enum Scope { All = 1, Enabled = 2, Auto = 4 }
    enum Seen { Show = 1, Hide = 2, Save = 4, Restore = 8 }

    sealed record Ground(Scheme Data, nint Ui);

    static readonly Shelf<Ground> Schemes = new("scheme");
    static readonly Dictionary<string, (nint Set, nint Tab)> Detached = [];

    static ToolPaletteManager Manager => ToolPaletteManager.Manager;

    static nint Window(string scheme)
    {
        var set = scheme.Length == 0 ? Native.Main() : Native.SetOf(Schemes[scheme].Ui);
        return set != 0 ? set : throw new OpError("NO_WINDOW", scheme.Length == 0
            ? "the Tool Palettes window has not been opened yet; open it with editor.toolpalette.window_show"
            : $"scheme '{scheme}' has no palette set yet; make one with editor.toolpalette.scheme_create");
    }

    static IEnumerable<CatalogItem> Catalogs(string scheme) =>
        (scheme.Length == 0 ? Manager.Catalogs : Schemes[scheme].Data.GetCatalogSet(CatalogTypeFlags.Catalog).Catalogs).Cast<CatalogItem>();

    static IEnumerable<string> SchemeNames => Enumerable.Range(0, Manager.Schemes.Count).Select(i => Manager.Schemes[i].Name);

    static IEnumerable<CatalogItem> StockCatalogs => Manager.StockToolCatalogs.Cast<CatalogItem>();

    static IEnumerable<CatalogItem> Within(CatalogItem item) => Enumerable.Range(0, item.ChildCount).Select(item.GetChild).SelectMany(c => Within(c).Prepend(c));

    static T One<T>(string key, IEnumerable<CatalogItem> roots) where T : CatalogItem
    {
        var found = roots.SelectMany(r => Within(r).Prepend(r)).OfType<T>().Where(i => Guid.TryParse(key, out var id) ? i.ID == id : i.Name == key).DistinctBy(i => i.ID).ToArray();
        return found.Length == 1 ? found[0]
            : found.Length == 0 ? throw new OpError("NOT_FOUND", $"no {typeof(T).Name.ToLowerInvariant()} is '{key}'")
            : throw new OpError("AMBIGUOUS", $"{found.Length} items are named '{key}'; give one id of {string.Join(", ", found.Select(f => f.ID))}");
    }

    static T Known<T>(string key) where T : CatalogItem => One<T>(key, Schemes.All.Keys.Prepend("").SelectMany(Catalogs).Concat(StockCatalogs));

    static T Mine<T>(T item) where T : CatalogItem => item.Keywords == Ours ? item
        : throw new OpError("NOT_OURS", $"'{item.Name}' was not made here, so it is not removed");

    static object Card(CatalogItem item) => new
    {
        id = item.ID, kind = item.GetType().Name.ToLowerInvariant(), name = item.Name, description = item.Description, tool_tip = item.ToolTipText, keywords = item.Keywords,
        children = item.ChildCount, made_here = item.Keywords == Ours, tool = item is Tool t ? Behaviour(t) : null
    };

    static object Behaviour(Tool tool) => new { type = Pick.Name((Kind)(int)tool.ToolType), flyout = tool.IsFlyoutEnabled, stock_tool = tool.StockToolId };

    static object Look(string scheme)
    {
        var set = Window(scheme);
        var root = Native.RootGroup(set, false);
        return new { scheme, palettes = Native.Palettes(set), active_group = Active(set), groups = root == 0 ? [] : Native.Groups(root).Select(Group) };
    }

    static object Group(nint group) => new
    {
        name = Native.NameOfGroup(group), palettes = Native.PalettesInGroup(group), made_here = Native.DescriptionOfGroup(group) == Ours, groups = Native.Groups(group).Select(Group)
    };

    static string Active(nint set) => Native.ActiveGroup(set) is not 0 and var group ? Native.NameOfGroup(group) : "";

    static nint Tab(nint set, string palette) => Native.Find(set, palette) is not 0 and var tab ? tab
        : throw new OpError("NOT_FOUND", $"no palette '{palette}' in that window; it shows {string.Join(", ", Native.Palettes(set))}");

    static (nint Parent, nint Group) FindGroup(nint parent, string name)
    {
        foreach (var group in Native.Groups(parent))
        {
            if (Native.NameOfGroup(group) == name) return (parent, group);
            if (FindGroup(group, name) is { Group: not 0 } deeper) return deeper;
        }
        return default;
    }

    static (nint Parent, nint Group) OneGroup(nint set, string name) => FindGroup(Native.RootGroup(set, true), name) is { Group: not 0 } found ? found
        : throw new OpError("NOT_FOUND", $"no palette group is named '{name}'");

    [Op("editor.toolpalette.global_init", "Make the tool palette library ready and count what it holds", Needs = Needs.Window)]
    static object Initialize(Job job)
    {
        var ready = Native.InitializeCatalogs();
        if (Native.SchemeCount(Native.Manager()) == 0) Native.InitializeUi();
        return new
        {
            catalogs_ready = ready, ui_ready = Native.Manager() != 0, window_open = Native.Main() != 0,
            catalogs = Manager.Catalogs.Count, stock_tool_catalogs = Manager.StockToolCatalogs.Count, schemes = Manager.Schemes.Count
        };
    }

    [Op("editor.toolpalette.window_get", "Read the tabs and groups of the Tool Palettes window", Needs = Needs.Window)]
    static object Get(Job job, [Description(InScheme)] string scheme = "") =>
        scheme.Length == 0 && Native.Main() == 0 ? new { open = false } : new { open = true, visible = scheme.Length == 0 ? Native.MainIsVisible(Native.Manager()) : (bool?)null, window = Look(scheme) };

    [Op("editor.toolpalette.window_show", "Show or hide the Tool Palettes window", Needs = Needs.Window)]
    static object ShowWindow(Job job, bool visible = true)
    {
        var before = Native.MainIsVisible(Native.Manager());
        var done = Native.ShowMain(Native.Manager(), visible);
        return new { visible_before = before, visible = Native.MainIsVisible(Native.Manager()), done };
    }

    [Op("editor.toolpalette.create", "Add an empty tab to the Tool Palettes window", Needs = Needs.Window)]
    static object Create(Job job, [Description("name; to remove, " + IdOrName)] string name, [Description(RemoveOurs)] bool remove = false)
    {
        var set = Window("");
        if (remove)
        {
            var old = Mine(One<Palette>(name, Catalogs("")));
            if (Detached.Remove(old.Name, out var kept)) Native.Delete(kept.Tab);
            else if (Native.Find(set, old.ID) is not 0 and var tab)
            {
                Native.Remove(set, tab);
                Native.Delete(tab);
            }
            old.Parent.DeleteChild(old);
            return new { removed = name, window = Look("") };
        }
        if (Native.Find(set, name) != 0) throw new OpError("ALREADY_EXISTS", $"a palette named '{name}' is already there");
        var before = Tabs().Select(p => p.ID).ToHashSet();
        if (Native.CreatePalette(Native.Manager(), name, 0) == 0) throw new OpError("CREATE_FAILED", $"AutoCAD did not make the palette '{name}'");
        var made = Tabs().First(p => !before.Contains(p.ID));
        made.Keywords = Ours;
        return new { palette = Card(made), window = Look("") };
    }

    static IEnumerable<Palette> Tabs() => Catalogs("").SelectMany(Within).OfType<Palette>();

    [Op("editor.toolpalette.stocktool_find", "Find the templates that tools are made from", Needs = Needs.Window)]
    static object FindStock(Job job, [Description("part of the name, or an id; empty lists all")] string find = "")
    {
        var tools = StockCatalogs.SelectMany(Within).OfType<StockTool>()
            .Where(t => Guid.TryParse(find, out var id) ? t.ID == id : t.Name.Contains(find, StringComparison.OrdinalIgnoreCase)).Select(Card).ToArray();
        return new { count = tools.Length, tools };
    }

    [Op("editor.toolpalette.add_tool", "Add a tool made from a stock tool to a palette; it carries no command text", Needs = Needs.Window)]
    static object AddTool(Job job, [Description(IdOrName)] string palette, string name,
        [Description("template from editor.toolpalette.stocktool_find, " + IdOrName)] string stockTool = "",
        string description = "", [Description(RemoveOurs)] bool remove = false)
    {
        var page = Known<Palette>(palette);
        if (remove)
        {
            page.DeleteChild(Mine(One<Tool>(name, [page])));
            return new { removed = name, palette = Card(page) };
        }
        if (stockTool.Length == 0) throw new OpError("MISSING_ARG", "stock_tool is required to make a tool");
        var tool = One<StockTool>(stockTool, StockCatalogs).CreateTool();
        tool.ID = Guid.NewGuid();
        tool.Name = name;
        tool.Description = description;
        tool.Keywords = Ours;
        var index = page.AddChild(tool);
        return new { index, tool = Card(tool), palette = Card(page) };
    }

    [Op("editor.toolpalette.tool_set_command", "Set how a tool behaves: its type, flyout, shape package and stock tool", Needs = Needs.Window)]
    static object SetTool(Job job, [Description(IdOrName)] string tool, [Description("normal, flyout, text or separator")] string? type = null,
        bool? flyout = null, [Description("package for a flyout, " + IdOrName)] string? shapePackage = null, [Description("template, " + IdOrName)] string? stockTool = null)
    {
        var item = Known<Tool>(tool);
        var before = Behaviour(item);
        var kind = type is null ? (Kind)(int)item.ToolType : Pick.One<Kind>("type", type);
        if (flyout is true && kind != Kind.Flyout) throw new OpError("INVALID_ARGUMENT", "only a tool of the type flyout has a flyout; give type = flyout too");
        if (type is not null) item.ToolType = (ToolType)(int)kind;
        if (stockTool is not null) item.StockToolId = One<StockTool>(stockTool, StockCatalogs).ID;
        if (shapePackage is not null) item.ShapePackage = Known<Package>(shapePackage);
        if (flyout is { } on && kind == Kind.Flyout) item.EnableFlyout(on);
        return new { before, tool = Card(item) };
    }

    [Op("editor.toolpalette.catalog_item_props", "Read or change the name and texts of a tool, palette or catalog", Needs = Needs.Window)]
    static object Properties(Job job, [Description(IdOrName)] string item, [Description("new name; the tab of a palette shows it after AutoCAD loads its palettes again")] string? name = null, string? description = null, string? toolTip = null)
    {
        var card = Known<CatalogItem>(item);
        var before = Card(card);
        if (name is not null) card.Name = name;
        if (description is not null) card.Description = description;
        if (toolTip is not null) card.ToolTipText = toolTip;
        return new { before, item = Card(card) };
    }

    [Op("editor.toolpalette.catalog_manager", "List catalogs, palettes and schemes, or look up one item", Needs = Needs.Window)]
    static object Browse(Job job, [Description("item to look up, " + IdOrName + "; empty lists the catalogs")] string item = "",
        [Description(InScheme)] string scheme = "", [Description("true writes the catalogs to the user's tool palette file now; otherwise AutoCAD does it when it saves")] bool save = false)
    {
        if (save && scheme.Length == 0) Manager.SaveCatalogs();
        else if (save) Schemes[scheme].Data.SaveCatalogs();
        if (item.Length > 0) return new { item = Card(Known<CatalogItem>(item)), children = Children(Known<CatalogItem>(item)), saved = save };
        return new
        {
            path = Manager.CatalogPath, catalogs = Catalogs(scheme).Select(c => new { catalog = Card(c), palettes = Children(c) }),
            stock_tool_catalogs = StockCatalogs.Select(Card), schemes = SchemeNames, saved = save
        };
    }

    static object[] Children(CatalogItem item) => [.. Enumerable.Range(0, item.ChildCount).Select(i => Card(item.GetChild(i)))];

    [Op("editor.toolpalette.export", "Write palettes to an .xtp file, or read them in from one", Needs = Needs.Window)]
    static object Export(Job job, string path, [Description("names of the palettes to write; empty writes all")] string[]? palettes = null,
        [Description("true adds the palettes of the file to the window; remove them with editor.toolpalette.create remove")] bool import = false, [Description(InScheme)] string scheme = "")
    {
        if (!Path.GetExtension(path).Equals(".xtp", StringComparison.OrdinalIgnoreCase)) throw new OpError("INVALID_ARGUMENT", "path must end in .xtp");
        var set = Window(scheme);
        var ui = Native.SchemeOf(set);
        if (!import)
        {
            var file = Pick.NewFile(path);
            var done = Native.Export(ui, file, [.. (palettes ?? []).Select(p => Tab(set, p))]) && File.Exists(file);
            return done ? new { path = file, bytes = new FileInfo(file).Length } : throw new OpError("EXPORT_FAILED", file);
        }
        var before = Catalogs(scheme).SelectMany(Within).Select(i => i.ID).ToHashSet();
        if (!Native.Import(ui, Pick.OldFile(path))) throw new OpError("IMPORT_FAILED", path);
        var added = Catalogs(scheme).SelectMany(Within).OfType<Palette>().Where(p => !before.Contains(p.ID)).ToArray();
        foreach (var palette in added) palette.Keywords = Ours;
        return new { path, added = added.Select(Card).ToArray(), window = Look(scheme) };
    }

    [Op("editor.toolpalette.refresh", "Reload palettes from their source, and show, hide, remember or restore the window", Needs = Needs.Window)]
    static object Refresh(Job job, [Description("all, enabled or auto")] string scope = "all", [Description("show, hide, save or restore; empty leaves it")] string state = "",
        [Description("number that names the remembered state")] int key = 1, [Description(InScheme)] string scheme = "")
    {
        var ui = Native.SchemeOf(Window(scheme));
        var option = state.Length == 0 ? 0 : (int)Pick.One<Seen>("state", state);
        return new { refreshed = Native.Refresh(ui, (int)Pick.One<Scope>("scope", scope)), state, state_changed = option != 0 && Native.ShowState(ui, option, key), window = Look(scheme) };
    }

    [Op("editor.toolpalette.group_create", "Make a palette group and put palettes in it", Needs = Needs.Window)]
    static object CreateGroup(Job job, string name, [Description("names of the palettes to put in it")] string[]? palettes = null,
        [Description("group to nest it in; empty puts it at the top")] string parent = "", [Description(RemoveOurs)] bool remove = false, [Description(InScheme)] string scheme = "")
    {
        var set = Window(scheme);
        if (remove)
        {
            var old = OneGroup(set, name);
            if (Native.DescriptionOfGroup(old.Group) != Ours) throw new OpError("NOT_OURS", $"group '{name}' was not made here, so it is not removed");
            if (Native.ActiveGroup(set) == old.Group) Native.ActivateGroup(set, Native.AllPalettes(set));
            Native.DeleteGroup(old.Parent, old.Group);
            return new { removed = name, window = Look(scheme) };
        }
        var root = Native.RootGroup(set, true);
        if (FindGroup(root, name).Group != 0) throw new OpError("ALREADY_EXISTS", $"a palette group named '{name}' is already there");
        var tabs = (palettes ?? []).Select(p => Tab(set, p)).ToArray();
        var group = Native.NewGroup(parent.Length == 0 ? root : OneGroup(set, parent).Group, name, Ours);
        foreach (var tab in tabs) Native.AddPalette(group, tab);
        return new { group = Group(group), window = Look(scheme) };
    }

    [Op("editor.toolpalette.group_activate", "Show only the palettes of one group", Needs = Needs.Window)]
    static object ActivateGroup(Job job, [Description("empty shows all palettes")] string name = "", [Description(InScheme)] string scheme = "")
    {
        var set = Window(scheme);
        var before = Active(set);
        var done = Native.ActivateGroup(set, name.Length == 0 ? Native.AllPalettes(set) : OneGroup(set, name).Group);
        return new { active_before = before, active = Active(set), done };
    }

    [Op("editor.toolpalette.scheme_register", "Register a scheme, a separate space for palette sets, or list them", Needs = Needs.Window)]
    static object Register(Job job, [Description("empty lists the schemes")] string name = "", [Description(RemoveOurs)] bool remove = false)
    {
        if (remove)
        {
            var old = Schemes.Take(name);
            CloseWindow(old);
            Native.DeleteScheme(old.Ui);
            Manager.Schemes.Remove(old.Data);
        }
        else if (name.Length > 0)
            Schemes.Add(name, () =>
            {
                if (SchemeNames.Contains(name)) throw new OpError("ALREADY_EXISTS", $"AutoCAD already has a scheme named '{name}'");
                var data = Manager.Schemes.Add(name);
                data.GetCatalogSet(CatalogTypeFlags.Catalog).Catalogs.Add(new Catalog { Name = name, ID = Guid.NewGuid() });
                return new Ground(data, Native.NewScheme(data.UnmanagedObject));
            });
        return new { made_here = Schemes.All.Keys, schemes = SchemeNames, ui_schemes = Native.SchemeCount(Native.Manager()) };
    }

    [Op("editor.toolpalette.scheme_create", "Open a new tool palette window of its own in a scheme", Needs = Needs.Window)]
    static object CreateSet(Job job, string scheme, string name = "", [Description("true closes the window of the scheme instead")] bool remove = false)
    {
        var ground = Schemes[scheme];
        if (remove) return new { scheme, removed = CloseWindow(ground) };
        if (name.Length == 0) throw new OpError("MISSING_ARG", "name is required to open a palette set");
        if (Native.SetOf(ground.Ui) != 0) throw new OpError("ALREADY_EXISTS", $"scheme '{scheme}' already has a palette set");
        if (Native.CreateSet(ground.Ui, name) == 0) throw new OpError("CREATE_FAILED", $"AutoCAD did not make the palette set '{name}'");
        foreach (var item in Catalogs(scheme).SelectMany(Within)) item.Keywords = Ours;
        return new { name, window = Look(scheme) };
    }

    static bool CloseWindow(Ground ground)
    {
        var set = Native.SetOf(ground.Ui);
        if (set == 0) return false;
        foreach (var (name, kept) in Detached.Where(d => d.Value.Set == set).ToArray())
        {
            Native.Delete(kept.Tab);
            Detached.Remove(name);
        }
        return Native.Unload(ground.Ui);
    }

    [Op("editor.toolpaletteset.add_palette", "Move a tab: take it out of a tool palette window, or put it into one", Needs = Needs.Window)]
    static object MoveTab(Job job, string palette, [Description("position among the tabs; -1 puts it last")] int index = -1,
        [Description("true takes the tab out and keeps it; call again without remove to put it back")] bool remove = false, [Description(InScheme)] string scheme = "")
    {
        var set = Window(scheme);
        if (remove)
        {
            var taken = Tab(set, palette);
            if (!Native.Remove(set, taken)) throw new OpError("REMOVE_FAILED", $"AutoCAD did not take out the tab '{palette}'");
            Detached[palette] = (set, taken);
        }
        else
        {
            var back = Detached.Remove(palette, out var kept);
            var tab = back ? kept.Tab : Tab(set, palette);
            if (!back) Native.Remove(set, tab);
            var count = Native.Palettes(set).Length;
            Native.Insert(set, index < 0 ? count : Math.Min(index, count), tab);
        }
        return new { palette, detached = Detached.Keys, window = Look(scheme) };
    }

    [Op("editor.toolpaletteset.show", "Show or hide a tool palette window and bring one tab to the front", Needs = Needs.Window)]
    static object Show(Job job, bool visible = true, [Description("tab to bring to the front")] string palette = "", [Description(InScheme)] string scheme = "")
    {
        var set = Window(scheme);
        var tab = palette.Length == 0 ? 0 : Tab(set, palette);
        var shown = Native.Show(set, visible);
        return new { visible, done = shown, palette, activated = tab != 0 && Native.Activate(set, tab), window = Look(scheme) };
    }
}
