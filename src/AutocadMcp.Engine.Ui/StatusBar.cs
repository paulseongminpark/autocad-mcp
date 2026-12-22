using System.ComponentModel;
using System.Drawing;
using System.Windows.Forms;
using Application = Autodesk.AutoCAD.ApplicationServices.Application;
using Autodesk.AutoCAD.Windows;
using StatusBar = Autodesk.AutoCAD.Windows.StatusBar;

namespace AutocadMcp.Engine.Ui;

static class StatusBarOps
{
    const string Own = "name given when it was made";
    const string IconFile = "path of an .ico file";
    const string Styles = "normal, pop_out, no_borders, stretch, command or pop_up";

    sealed class Cell(StatusBarItem item)
    {
        public StatusBarItem Item => item;
        public int Pressed { get; set; }
        public List<Choice> Choices { get; } = [];
        public ContextMenuStrip? Menu { get; set; }
        public string? Bubble { get; set; }
    }

    static readonly Shelf<Cell> Panes = new("pane");
    static readonly Shelf<Cell> Trays = new("tray item");

    static StatusBar Bar => Application.StatusBar ?? throw new OpError("NO_STATUS_BAR", "this AutoCAD window has no status bar");

    [Op("editor.statusbar.get", "List the panes and tray items of the status bar, and how often the user pressed the ones made here", Needs = Needs.Window)]
    static object Get(Job job) => new { panes = Bar.Panes.Cast<Pane>().Select(p => Card(Panes, p)).ToArray(), tray_items = Bar.TrayItems.Cast<TrayItem>().Select(t => Card(Trays, t)).ToArray() };

    [Op("editor.statusbar.add_pane", "Add a pane to the status bar", Needs = Needs.Window)]
    static object AddPane(Job job, string name, string text, string toolTip = "", [Description("position from the left; -1 puts it last")] int index = -1,
        [Description(Styles)] string style = "normal", int? minWidth = null, int? maxWidth = null, [Description(IconFile)] string icon = "")
    {
        var shape = Pick.One<PaneStyles>("style", style);
        var picture = icon.Length == 0 ? null : new Icon(Pick.OldFile(icon));
        var panes = Bar.Panes;
        var cell = Panes.Add(name, () =>
        {
            var pane = new Pane { Text = text, ToolTipText = toolTip, Style = shape, Visible = true, Enabled = true };
            if (picture is not null) pane.Icon = picture;
            Widen(pane, minWidth, maxWidth);
            return Listen(pane);
        });
        if (index < 0 || index >= panes.Count) panes.Add((Pane)cell.Item); else panes.Insert(index, (Pane)cell.Item);
        return Updated(Panes, cell);
    }

    [Op("editor.statusbar.pane", "Add a pane, a tray item, or a menu line on a pane", Needs = Needs.Window)]
    static object Add(Job job, [Description("pane, tray or menu_item")] string kind, [Description("name of the new item; for menu_item the pane it belongs to")] string name,
        [Description("text of the pane or menu line")] string text = "", string toolTip = "") => kind switch
    {
        "pane" => AddPane(job, name, text, toolTip),
        "tray" => AddTray(job, name, toolTip),
        "menu_item" => Menu(job, name, [.. Panes[name].Choices.Select(c => c.Text), text]),
        _ => throw new OpError("INVALID_ARGUMENT", $"kind: '{kind}' is not one of pane, tray, menu_item")
    };

    [Op("editor.statusbar.pane_config", "Change a pane that was made here", Needs = Needs.Window)]
    static object SetPane(Job job, [Description(Own)] string name, string? text = null, string? toolTip = null, [Description(Styles)] string? style = null,
        int? minWidth = null, int? maxWidth = null, bool? visible = null, bool? enabled = null, [Description(IconFile)] string? icon = null)
    {
        var cell = Panes[name];
        var pane = (Pane)cell.Item;
        var before = Card(Panes, pane);
        if (style is not null) pane.Style = Pick.One<PaneStyles>("style", style);
        if (text is not null) pane.Text = text;
        Widen(pane, minWidth, maxWidth);
        Configure(pane, toolTip, visible, enabled, icon);
        return new { before, after = Updated(Panes, cell) };
    }

    [Op("editor.statusbar.context_menu", "Give a pane made here a menu for the right mouse button; a choice is only counted", Needs = Needs.Window)]
    static object Menu(Job job, [Description("name of the pane")] string name, [Description("lines of the menu; an empty list removes it")] string[] items,
        [Description("true also opens the menu now, at the mouse pointer")] bool show = false)
    {
        var cell = Panes[name];
        cell.Menu?.Dispose();
        cell.Menu = null;
        cell.Choices.Clear();
        if (items.Length > 0)
        {
            cell.Choices.AddRange(Choice.From(items));
            cell.Menu = new ContextMenuStrip();
            foreach (var choice in cell.Choices) cell.Menu.Items.Add(choice.Text, null, (_, _) => choice.Choose());
            if (show) cell.Menu.Show(Cursor.Position);
        }
        return Card(Panes, cell.Item);
    }

    [Op("editor.statusbar.remove_pane", "Remove a pane that was made here", Needs = Needs.Window)]
    static object RemovePane(Job job, [Description(Own)] string name = "", [Description("true removes every pane that was made here")] bool all = false) =>
        Remove(Panes, name, all, cell => Bar.Panes.Remove((Pane)cell.Item));

    [Op("editor.tray.add_item", "Add an icon to the tray of the status bar", Needs = Needs.Window)]
    static object AddTray(Job job, string name, string toolTip = "", [Description(IconFile + "; empty uses an information sign")] string icon = "")
    {
        var picture = icon.Length == 0 ? SystemIcons.Information : new Icon(Pick.OldFile(icon));
        var tray = Bar.TrayItems;
        var cell = Trays.Add(name, () => Listen(new TrayItem { Icon = picture, ToolTipText = toolTip, Visible = true, Enabled = true }));
        tray.Add((TrayItem)cell.Item);
        return Updated(Trays, cell);
    }

    [Op("editor.tray.item_config", "Change a tray item that was made here, or show a notification from it", Needs = Needs.Window)]
    static object SetTray(Job job, [Description(Own)] string name, string? toolTip = null, bool? visible = null, bool? enabled = null, [Description(IconFile)] string? icon = null,
        [Description("title of a notification to show")] string? title = null, [Description("text of the notification")] string text = "",
        [Description("text of a link in the notification")] string linkText = "", [Description("https address the link opens when the user presses it")] string link = "",
        [Description("none, information, critical or warning")] string sign = "information", [Description("true closes the notifications of this item first")] bool closeNotifications = false)
    {
        if (link.Length > 0 && !(Uri.TryCreate(link, UriKind.Absolute, out var address) && address.Scheme == Uri.UriSchemeHttps)) throw new OpError("INVALID_ARGUMENT", "link must be an https address");
        var kind = Pick.One<IconType>("sign", sign);
        var cell = Trays[name];
        var tray = (TrayItem)cell.Item;
        var before = Card(Trays, tray);
        Configure(tray, toolTip, visible, enabled, icon);
        if (closeNotifications) tray.CloseBubbleWindows();
        if (title is not null)
        {
            var bubble = new TrayItemBubbleWindow { Title = title, Text = text, HyperText = linkText, HyperLink = link, IconType = kind };
            bubble.Closed += (_, e) => cell.Bubble = Pick.Name(e.CloseReason);
            cell.Bubble = "open";
            tray.ShowBubbleWindow(bubble);
        }
        return new { before, after = Updated(Trays, cell) };
    }

    [Op("editor.tray.remove", "Remove a tray item that was made here", Needs = Needs.Window)]
    static object RemoveTray(Job job, [Description(Own)] string name = "", [Description("true removes every tray item that was made here")] bool all = false) =>
        Remove(Trays, name, all, cell => { ((TrayItem)cell.Item).CloseBubbleWindows(); Bar.TrayItems.Remove((TrayItem)cell.Item); });

    static Cell Listen(StatusBarItem item)
    {
        var cell = new Cell(item);
        item.MouseDown += (_, e) =>
        {
            if (e.Button == MouseButtons.Right) cell.Menu?.Show(Cursor.Position); else cell.Pressed++;
        };
        return cell;
    }

    static void Configure(StatusBarItem item, string? toolTip, bool? visible, bool? enabled, string? icon)
    {
        if (icon is not null) item.Icon = new Icon(Pick.OldFile(icon));
        if (toolTip is not null) item.ToolTipText = toolTip;
        if (visible is { } v) item.Visible = v;
        if (enabled is { } e) item.Enabled = e;
    }

    static void Widen(Pane pane, int? least, int? most)
    {
        if (least is { } a) pane.MinimumWidth = a;
        if (most is { } b) pane.MaximumWidth = b;
    }

    static object Remove(Shelf<Cell> shelf, string name, bool all, Action<Cell> take)
    {
        if (name.Length == 0 && !all) throw new OpError("MISSING_ARG", "name is required, or all = true");
        string[] names = all ? [.. shelf.All.Keys] : [name];
        foreach (var one in names)
        {
            var cell = shelf.Take(one);
            take(cell);
            cell.Menu?.Dispose();
            cell.Item.Dispose();
        }
        Bar.Update();
        return new { removed = names, left = shelf.All.Keys };
    }

    static object Updated(Shelf<Cell> shelf, Cell cell)
    {
        Bar.Update();
        return Card(shelf, cell.Item);
    }

    static object Card(Shelf<Cell> shelf, StatusBarItem item)
    {
        var (name, cell) = shelf.All.FirstOrDefault(p => p.Value.Item.UnmanagedObject == item.UnmanagedObject);
        var pane = item as Pane;
        return new
        {
            name, text = pane?.Text, tool_tip = item.ToolTipText, visible = item.Visible, enabled = item.Enabled, style = pane is null ? null : Pick.Name(pane.Style),
            min_width = pane?.MinimumWidth, max_width = pane?.MaximumWidth, made_here = cell is not null, pressed = cell?.Pressed, menu = cell?.Choices, notification = cell?.Bubble
        };
    }
}
