using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Autodesk.AutoCAD.Windows;
using Size = System.Drawing.Size;

namespace AutocadMcp.Engine.Ui;

static class Palettes
{
    const string Sides = "none, left, top, right or bottom";
    const string Closes = "true closes the palette set and forgets it instead";
    const string Labels = "labels of buttons under the text; a press is only counted, and any answer about this palette set shows the count";

    sealed record Page(string Name, string Text = "", string[]? Buttons = null);

    sealed record Layout(string Name, Page[]? Panels = null, string Dock = "none", string[]? DockSides = null, int X = 200, int Y = 200, int Width = 300, int Height = 400,
        int Opacity = 100, bool AutoRollUp = false, bool RolledUp = false, string TitleBar = "left", string[]? Style = null, bool Visible = true);

    sealed record Panel(string Name, string Text, Choice[] Buttons);

    sealed record Board(PaletteSet Set, List<Panel> Panels)
    {
        public DockSides Allowed { get; set; }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Edges { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] static extern nint GetAncestor(nint window, int which);
    [DllImport("user32.dll")] static extern bool GetWindowRect(nint window, out Edges edges);

    static readonly PaletteSetStyles[] Switches = [PaletteSetStyles.ShowCloseButton, PaletteSetStyles.ShowAutoHideButton, PaletteSetStyles.ShowPropertiesMenu, PaletteSetStyles.Snappable, PaletteSetStyles.NameEditable];
    static readonly string[] Usual = ["show_close_button", "show_auto_hide_button", "show_properties_menu", "snappable"];
    static readonly DockSides[] AllSides = [DockSides.Left, DockSides.Top, DockSides.Right, DockSides.Bottom];
    static readonly Shelf<Board> Boards = new("palette set");

    [Op("editor.palette.create", "Open a palette set with one panel of text and buttons", Needs = Needs.Window)]
    static object Create(Job job, string name, string text = "", [Description(Labels)] string[]? buttons = null,
        [Description(Sides)] string dock = "none", int width = 300, int height = 400, [Description(Closes)] bool close = false) =>
        close ? Close(name) : Open(new(name, [new(name, text, buttons)], dock, null, Width: width, Height: height));

    [Op("editor.palette.create_dockable", "Open an empty floating palette set that may dock only at the sides given", Needs = Needs.Window)]
    static object CreateDockable(Job job, string name, [Description("sides it may dock at: left, top, right, bottom; empty allows all")] string[]? sides = null,
        int x = 200, int y = 200, int width = 300, int height = 400, [Description(Closes)] bool close = false) =>
        close ? Close(name) : Open(new(name, [], "none", sides, x, y, width, height));

    [Op("editor.palette.add_palette", "Add a panel to a palette set, bring one to the front or remove one", Needs = Needs.Window)]
    static object AddPanel(Job job, [Description("name of the palette set")] string set, [Description("name of the panel")] string name, string text = "",
        [Description(Labels)] string[]? buttons = null, [Description("true brings the panel to the front, and makes it only when it is not there yet")] bool activate = true, bool remove = false)
    {
        var board = Boards[set];
        var index = board.Panels.FindIndex(p => p.Name == name);
        if (remove)
        {
            if (index < 0) throw new OpError("NOT_FOUND", $"palette set '{set}' has no panel '{name}'");
            board.Set.Remove(index);
            board.Panels.RemoveAt(index);
            return Show(board);
        }
        if (index < 0)
        {
            Add(board, new(name, text, buttons));
            index = board.Panels.Count - 1;
        }
        else if (text.Length > 0 || buttons is not null) throw new OpError("ALREADY_EXISTS", $"palette set '{set}' already has a panel '{name}'; remove it first");
        if (activate) board.Set.Activate(index);
        return Show(board);
    }

    [Op("editor.palette.dock", "Dock a palette set at one side of the AutoCAD window, or let it float", Needs = Needs.Window)]
    static object Dock(Job job, [Description("name of the palette set")] string set, [Description(Sides)] string? side = null,
        [Description("sides it may dock at: left, top, right, bottom")] string[]? allowed = null)
    {
        var board = Boards[set];
        if (allowed is not null) board.Set.DockEnabled = board.Allowed = Allowed(allowed);
        if (side is not null) Place(board, Pick.One<DockSides>("side", side));
        return Show(board);
    }

    [Op("editor.palette.style", "Change the look of a palette set", Needs = Needs.Window)]
    static object Style(Job job, [Description("name of the palette set")] string set, [Description("title to show")] string? title = null, [Description("percent, 10 to 100")] int? opacity = null,
        bool? autoRollUp = null, bool? rolledUp = null, [Description("left or right")] string? titleBar = null,
        [Description("what is switched on, all others go off: show_close_button, show_auto_hide_button, show_properties_menu, snappable, name_editable")] string[]? style = null, bool? visible = null)
    {
        var board = Boards[set];
        var before = Show(board);
        var window = board.Set;
        if (opacity is < 10 or > 100) throw new OpError("INVALID_ARGUMENT", "opacity must be from 10 to 100");
        var look = style is null ? window.Style : Switched(window.Style, style);
        var bar = titleBar is null ? window.TitleBarLocation : Pick.One<PaletteSetTitleBarLocation>("title_bar", titleBar);
        if ((autoRollUp is true || rolledUp is true) && !look.HasFlag(PaletteSetStyles.ShowAutoHideButton))
            throw new OpError("INVALID_ARGUMENT", "a palette set rolls up only with show_auto_hide_button in its style");
        if (rolledUp is true && window.Dock != DockSides.None) throw new OpError("INVALID_ARGUMENT", "a docked palette set does not roll up; let it float first");
        if (style is not null) window.Style = look;
        if (titleBar is not null) window.TitleBarLocation = bar;
        if (title is not null) window.Name = title;
        if (opacity is { } o) window.Opacity = o;
        if (autoRollUp is { } a) RollAlone(window, a);
        if (rolledUp is { } r) window.RolledUp = r;
        if (visible is { } v) window.Visible = v;
        return new { before, after = Show(board) };
    }

    [Op("editor.palette.persist", "Save a palette set, its panels and its place to a JSON file, or open it again from one", Needs = Needs.Window)]
    static object Persist(Job job, string path, [Description("name of the palette set to save")] string set = "", [Description("true opens the palette set that the file describes")] bool restore = false)
    {
        if (restore) return Open(JsonSerializer.Deserialize<Layout>(File.ReadAllBytes(Pick.OldFile(path)), Wire.Options) ?? throw new OpError("INVALID_ARGUMENT", $"{path} holds no palette set"));
        var file = Pick.NewFile(path);
        var board = Boards[set];
        var window = board.Set;
        var rolled = window.RolledUp;
        if (rolled) window.RolledUp = false;
        var place = Place(window);
        if (rolled) window.RolledUp = true;
        var layout = new Layout(set, [.. board.Panels.Select(p => new Page(p.Name, p.Text, [.. p.Buttons.Select(b => b.Text)]))], Side(window), Sided(board.Allowed),
            place.X, place.Y, place.Width, place.Height, window.Opacity, window.AutoRollUp, rolled, Pick.Name(window.TitleBarLocation), Named(window.Style), window.Visible);
        File.WriteAllBytes(file, JsonSerializer.SerializeToUtf8Bytes(layout, Wire.Options));
        return new { path = file, layout };
    }

    static object Open(Layout layout)
    {
        var allowed = layout.DockSides is null ? AllSides.Aggregate((a, b) => a | b) : Allowed(layout.DockSides);
        var side = Pick.One<DockSides>("dock", layout.Dock);
        var bar = Pick.One<PaletteSetTitleBarLocation>("title_bar", layout.TitleBar);
        var style = Switched(default, layout.Style ?? Usual);
        var board = Boards.Add(layout.Name, () => new(new PaletteSet(layout.Name) { Style = style }, []));
        foreach (var page in layout.Panels ?? []) Add(board, page);
        var window = board.Set;
        window.DockEnabled = board.Allowed = allowed;
        window.Visible = true;
        Place(board, side);
        if (side == DockSides.None) window.Location = new(layout.X, layout.Y);
        window.Size = new Size(layout.Width, layout.Height);
        window.TitleBarLocation = bar;
        window.Opacity = layout.Opacity;
        RollAlone(window, layout.AutoRollUp);
        if (layout.RolledUp) window.RolledUp = true;
        window.Visible = layout.Visible;
        return Show(board);
    }

    static object Close(string name)
    {
        var window = Boards.Take(name).Set;
        window.Visible = false;
        window.Dispose();
        return new { closed = name, left = Boards.All.Keys };
    }

    static void Add(Board board, Page page)
    {
        var panel = new Panel(page.Name, page.Text, Choice.From(page.Buttons));
        var column = new StackPanel { Margin = new Thickness(8) };
        if (page.Text.Length > 0) column.Children.Add(new TextBlock { Text = page.Text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
        foreach (var choice in panel.Buttons)
        {
            var button = new Button { Content = choice.Text, Margin = new Thickness(0, 0, 0, 4), Padding = new Thickness(8, 4, 8, 4) };
            button.Click += (_, _) => choice.Choose();
            column.Children.Add(button);
        }
        board.Set.AddVisual(page.Name, new ScrollViewer { Content = column, Background = System.Windows.SystemColors.WindowBrush, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, true);
        board.Panels.Add(panel);
    }

    static object Show(Board board)
    {
        var window = board.Set;
        var place = Place(window);
        return new
        {
            name = Boards.All.First(b => b.Value == board).Key, title = window.Name, visible = window.Visible, dock = Side(window), dock_sides = Sided(board.Allowed),
            x = place.X, y = place.Y, width = place.Width, height = place.Height, opacity = window.Opacity,
            auto_roll_up = window.AutoRollUp, rolled_up = window.RolledUp, title_bar = Pick.Name(window.TitleBarLocation), style = Named(window.Style), panels = board.Panels
        };
    }

    static void Place(Board board, DockSides side)
    {
        board.Set.DockEnabled = board.Allowed |= side;
        board.Set.Dock = side;
    }

    static Rectangle Place(PaletteSet window)
    {
        GetWindowRect(window.Dock == DockSides.None ? GetAncestor(window.Handle, 2) : window.Handle, out var edges);
        return Rectangle.FromLTRB(edges.Left, edges.Top, edges.Right, edges.Bottom);
    }

    static string Side(PaletteSet window) => window.Dock == DockSides.None ? "none" : Pick.Name(window.DockEnabled);

    static void RollAlone(PaletteSet window, bool on)
    {
        if (window.AutoRollUp == on) return;
        try { window.AutoRollUp = on; }
        catch (InvalidOperationException) when (window.AutoRollUp == on) { }
    }

    static DockSides Allowed(string[] sides) => sides.Aggregate(DockSides.None, (all, side) => all | Pick.One<DockSides>("sides", side));

    static string[] Sided(DockSides sides) => [.. AllSides.Where(s => sides.HasFlag(s)).Select(Pick.Name)];

    static PaletteSetStyles Switched(PaletteSetStyles now, string[] on) =>
        on.Select(o => Pick.One<PaletteSetStyles>("style", o)).Aggregate(Switches.Aggregate(now, (all, s) => all & ~s), (all, s) => all | s);

    static string[] Named(PaletteSetStyles style) => [.. Switches.Where(s => style.HasFlag(s)).Select(Pick.Name)];
}
