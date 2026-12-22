using System.ComponentModel;
using System.Drawing;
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

    sealed record Board(PaletteSet Set, List<Panel> Panels);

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
        if (allowed is not null) board.Set.DockEnabled = Allowed(allowed);
        if (side is not null) Place(board.Set, side);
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
        if (style is not null) window.Style = Switched(window.Style, style);
        if (titleBar is not null) window.TitleBarLocation = Pick.One<PaletteSetTitleBarLocation>("title_bar", titleBar);
        if (title is not null) window.Name = title;
        if (opacity is { } o) window.Opacity = o;
        if (autoRollUp is { } a) window.AutoRollUp = a;
        if (rolledUp is { } r) window.RolledUp = r;
        if (visible is { } v) window.Visible = v;
        return new { before, after = Show(board) };
    }

    [Op("editor.palette.persist", "Save a palette set, its panels and its place to a JSON file, or open it again from one", Needs = Needs.Window)]
    static object Persist(Job job, string path, [Description("name of the palette set to save")] string set = "", [Description("true opens the palette set that the file describes")] bool restore = false)
    {
        if (restore) return Open(JsonSerializer.Deserialize<Layout>(File.ReadAllBytes(Pick.OldFile(path)), Wire.Options) ?? throw new OpError("INVALID_ARGUMENT", $"{path} holds no palette set"));
        var board = Boards[set];
        var window = board.Set;
        var layout = new Layout(set, [.. board.Panels.Select(p => new Page(p.Name, p.Text, [.. p.Buttons.Select(b => b.Text)]))], Pick.Name(window.Dock), Sided(window.DockEnabled),
            window.Location.X, window.Location.Y, window.Size.Width, window.Size.Height, window.Opacity, window.AutoRollUp, window.RolledUp, Pick.Name(window.TitleBarLocation), Named(window.Style), window.Visible);
        var file = Pick.NewFile(path);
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
        window.DockEnabled = allowed | side;
        window.Visible = true;
        window.Dock = side;
        if (side == DockSides.None) window.Location = new(layout.X, layout.Y);
        window.Size = new Size(layout.Width, layout.Height);
        window.TitleBarLocation = bar;
        window.Opacity = layout.Opacity;
        window.AutoRollUp = layout.AutoRollUp;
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

    static object Show(Board board) => new
    {
        name = Boards.All.First(b => b.Value == board).Key, title = board.Set.Name, visible = board.Set.Visible, dock = Pick.Name(board.Set.Dock), dock_sides = Sided(board.Set.DockEnabled),
        x = board.Set.Location.X, y = board.Set.Location.Y, width = board.Set.Size.Width, height = board.Set.Size.Height, opacity = board.Set.Opacity,
        auto_roll_up = board.Set.AutoRollUp, rolled_up = board.Set.RolledUp, title_bar = Pick.Name(board.Set.TitleBarLocation), style = Named(board.Set.Style), panels = board.Panels
    };

    static void Place(PaletteSet window, string side)
    {
        var place = Pick.One<DockSides>("side", side);
        window.DockEnabled |= place;
        window.Dock = place;
    }

    static DockSides Allowed(string[] sides) => sides.Aggregate(DockSides.None, (all, side) => all | Pick.One<DockSides>("sides", side));

    static string[] Sided(DockSides sides) => [.. AllSides.Where(s => sides.HasFlag(s)).Select(Pick.Name)];

    static PaletteSetStyles Switched(PaletteSetStyles now, string[] on) =>
        on.Select(o => Pick.One<PaletteSetStyles>("style", o)).Aggregate(Switches.Aggregate(now, (all, s) => all & ~s), (all, s) => all | s);

    static string[] Named(PaletteSetStyles style) => [.. Switches.Where(s => style.HasFlag(s)).Select(s => JsonNamingPolicy.SnakeCaseLower.ConvertName(s.ToString()))];
}
