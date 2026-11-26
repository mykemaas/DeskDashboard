using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DeskDashboard.KvmAgent.Editor;
using DeskDashboard.KvmAgent.Launchers;
// WinForms (still referenced until 8.10) brings a global using System.Windows.Forms; these names mean Avalonia's here.
using Button = Avalonia.Controls.Button;
using Control = Avalonia.Controls.Control;
using HorizontalAlignment = Avalonia.Layout.HorizontalAlignment;
using Orientation = Avalonia.Layout.Orientation;
using TextBox = Avalonia.Controls.TextBox;
using UserControl = Avalonia.Controls.UserControl;
using ListBox = Avalonia.Controls.ListBox;
using Brushes = Avalonia.Media.Brushes;
using Color = Avalonia.Media.Color;
using Image = Avalonia.Controls.Image;
using ToolTip = Avalonia.Controls.ToolTip;
using KeyEventArgs = Avalonia.Input.KeyEventArgs;
using Key = Avalonia.Input.Key;
using Cursor = Avalonia.Input.Cursor;
using Size = Avalonia.Size;
using Bitmap = Avalonia.Media.Imaging.Bitmap;
using MenuItem = Avalonia.Controls.MenuItem;
using Point = Avalonia.Point;

namespace DeskDashboard.KvmAgent.Ui;

/// <summary>A page with its own unsaved changes (the window asks before leaving it or closing).</summary>
internal interface IEditingPage
{
    bool Dirty { get; }

    /// <summary>What the "Save changes?" dialog names ("Launchers").</summary>
    string What { get; }

    /// <summary>A one-line summary of the changes for that dialog.</summary>
    string Summary { get; }

    /// <summary>Saves; false (and the page says why) if it couldn't.</summary>
    bool Save();

    void Revert();

    /// <summary>The page's save bar, shown under the page outside its scrolling.</summary>
    Control SaveBar { get; }
}

/// <summary>
/// Launchers (agent design 03, Phase 8.4): the apps, links and folders this PC's panel can open. A live preview of
/// the panel's tiles, two groups (on the panel, in order; under "More") you drag between, details in plain words,
/// Test with its answer beside it, and a save bar that says what changed.
/// </summary>
internal sealed class LaunchersPage : UserControl, IEditingPage
{
    private const double RowHeight = 48;
    private readonly LauncherStore _store;
    private readonly ShellLauncher _shell;
    private readonly LauncherDraft _draft;
    private readonly Dictionary<string, Bitmap?> _icons = [];
    private readonly HashSet<string> _iconQueue = [];
    private readonly DispatcherTimer _iconTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly StackPanel _list = new();
    private readonly Border _preview = new() { CornerRadius = new CornerRadius(8), Padding = new Thickness(12), Background = new SolidColorBrush(Color.Parse("#0B0F14")) };
    private readonly ContentControl _details = new();
    private readonly ContentControl _body = new();
    private readonly Border _saveBar = new() { IsVisible = false, Padding = new Thickness(24, 10), BorderThickness = new Thickness(0, 1, 0, 0) };
    private readonly TextBlock _saveTitle = new() { FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _saveDetail = new() { FontSize = 12, Opacity = 0.75, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _saveProblem = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly Button _undo;
    private Grid? _split;
    private string? _selected;
    private bool _typing;
    private bool _diskChanged;

    // drag and drop
    private string? _pressId;
    private Point _pressAt;
    private bool _dragging;
    private (bool OnPanel, int Position)? _drop;

    public LaunchersPage(LauncherStore store, ShellLauncher shell)
    {
        _store = store;
        _shell = shell;
        _draft = new LauncherDraft(store.Launchers);
        _selected = _draft.Items.FirstOrDefault()?.Id;

        var add = new Button { Content = Ui.IconLabel(Glyphs.Add, "Add"), Classes = { "accent" }, VerticalAlignment = VerticalAlignment.Top };
        add.Flyout = AddMenu();
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        DockPanel.SetDock(add, Avalonia.Controls.Dock.Right);
        header.Children.Add(add);
        header.Children.Add(new StackPanel
        {
            Children =
            {
                new TextBlock { Text = "Launchers", FontSize = 28, FontWeight = FontWeight.SemiBold },
                Ui.Caption("Tap one on the panel to open it here. The panel only ever sees names and icons."),
            },
        });
        Content = new StackPanel { Spacing = 0, Children = { header, _body } };

        _undo = Ui.Button("Undo", () => _draft.Undo());
        _undo.Content = Ui.IconLabel(Glyphs.Undo, "Undo");
        var revert = Ui.Button("Revert", Revert);
        var save = Ui.Button("Save", () => Save());
        save.Classes.Add("accent");
        save.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { new TextBlock { Text = "Save" }, new TextBlock { Text = "Ctrl+S", Opacity = 0.7, FontSize = 12, VerticalAlignment = VerticalAlignment.Center } } };
        foreach (var b in new[] { _undo, revert, save }) b.Margin = new Thickness(0);
        var dot = new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), VerticalAlignment = VerticalAlignment.Center };
        dot.Bind(Border.BackgroundProperty, dot.GetResourceObservable("AgentAccentBrush"));
        var bar = new DockPanel();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _undo, revert, save } };
        DockPanel.SetDock(buttons, Avalonia.Controls.Dock.Right);
        bar.Children.Add(buttons);
        bar.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { dot, _saveTitle, _saveDetail } });
        _saveBar.Child = new StackPanel { Spacing = 4, Children = { bar, _saveProblem } };
        _saveBar.Bind(Border.BackgroundProperty, _saveBar.GetResourceObservable("AgentCardBrush"));
        _saveBar.Bind(Border.BorderBrushProperty, _saveBar.GetResourceObservable("AgentStrokeBrush"));

        _draft.Changed += (_, _) => Refresh();
        _store.Changed += (_, _) => Dispatcher.UIThread.Post(OnStoreChanged);
        _iconTimer.Tick += (_, _) => LoadIcons();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.S && e.KeyModifiers.HasFlag(KeyModifiers.Control)) { Save(); e.Handled = true; }
            else if (e.Key == Key.Z && e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Source is not TextBox) { _draft.Undo(); e.Handled = true; }
        };
        Refresh();
    }

    // ---- IEditingPage

    public bool Dirty => _draft.Dirty;
    public string What => "Launchers";
    public string Summary => string.Join(" · ", _draft.Changes());
    public Control SaveBar => _saveBar;

    public bool Save()
    {
        if (!_draft.Dirty) return true;
        if (LauncherStore.Validate(_draft.Items) is { } problem) { Problem(problem); return false; }
        try
        {
            _store.Save(_draft.Items);
            _draft.MarkSaved();
            _diskChanged = false;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Problem($"Couldn't save: {ex.Message}");
            return false;
        }
    }

    public void Revert()
    {
        _diskChanged = false;
        _draft.Reset(_store.Launchers);
        if (_selected is not null && _draft.IndexOf(_selected) < 0) _selected = _draft.Items.FirstOrDefault()?.Id;
        BuildDetails();
    }

    private void Problem(string text)
    {
        _saveProblem.Text = text;
        _saveProblem.Foreground = new SolidColorBrush(Ui.ToneColor(StatusTone.Bad));
    }

    private void OnStoreChanged()
    {
        // launchers.json changed on disk (a hand edit, or the old editor): take it unless there's unsaved work here.
        if (_store.Launchers.SequenceEqual(_draft.Saved)) return;
        if (!_draft.Dirty) { Revert(); return; }
        _diskChanged = true;
        Refresh();
    }

    // ---- building

    private void Refresh()
    {
        if (_draft.Items.Count == 0) { _body.Content = Empty(); }
        else
        {
            if (_body.Content is not Grid) _body.Content = _split ??= Split(); // built once: it holds the list, preview and details
            BuildList();
            BuildPreview();
            if (!_typing) BuildDetails();
        }
        var changes = _draft.Changes();
        _saveBar.IsVisible = _draft.Dirty || _diskChanged;
        _saveTitle.Text = _draft.Dirty ? $"{changes.Count} unsaved change{(changes.Count == 1 ? "" : "s")} in Launchers" : "Launchers";
        _saveDetail.Text = string.Join(" · ", changes);
        _undo.IsEnabled = _draft.CanUndo;
        _saveProblem.Text = _diskChanged ? $"{LauncherStore.FileName} changed on disk: Revert to load it, or Save to keep yours." : "";
        _saveProblem.Foreground = new SolidColorBrush(Ui.ToneColor(StatusTone.Warn));
    }

    private Grid Split()
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,16,360"), RowDefinitions = new RowDefinitions("Auto,Auto") };
        grid.Children.Add(_preview);
        Grid.SetColumnSpan(_preview, 3);
        _preview.Margin = new Thickness(0, 0, 0, 16);
        var list = Ui.Card(_list);
        list.Padding = new Thickness(0, 4);
        list.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetRow(list, 1);
        grid.Children.Add(list);
        var details = Ui.Card(_details);
        details.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetRow(details, 1);
        Grid.SetColumn(details, 2);
        grid.Children.Add(details);
        _list.PointerMoved += OnDragMove;
        _list.PointerReleased += OnDragEnd;
        _list.PointerCaptureLost += (_, _) => EndDrag();
        return grid;
    }

    private Control Empty()
    {
        var addApp = Ui.Button("Add an app", AddAppAsync);
        addApp.Classes.Add("accent");
        addApp.Content = Ui.IconLabel(Glyphs.Apps, "Add an app");
        var addLink = Ui.Button("Add a link", AddLinkAsync);
        addLink.Content = Ui.IconLabel(Glyphs.Link, "Add a link");
        var card = Ui.Card(new StackPanel
        {
            Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 32),
            Children =
            {
                new TextBlock { Text = Glyphs.Apps, FontFamily = Ui.Glyph.Font, FontSize = 40, HorizontalAlignment = HorizontalAlignment.Center, Opacity = 0.7 },
                new TextBlock { Text = "Nothing on the panel yet", FontSize = 16, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center },
                new TextBlock { Text = "Add the apps you open most. They appear on the panel's PC Controls page while this PC has the keyboard.", TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxWidth = 460, Opacity = 0.75 },
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Spacing = 8, Margin = new Thickness(0, 8, 0, 0), Children = { addApp, addLink } },
            },
        });
        return card;
    }

    private void BuildPreview()
    {
        var (tiles, more) = LauncherDraft.Preview(_draft.Items);
        var grid = new UniformGrid { Columns = 8, Rows = 1 };
        foreach (var l in tiles) grid.Children.Add(Tile(IconFor(l), l.Name, l.Id == _selected));
        if (more > 0) grid.Children.Add(Tile(null, $"More ({more})", false, Glyphs.More));
        var label = new TextBlock { Text = "ON THE PANEL (PC CONTROLS PAGE)", FontSize = 11, FontWeight = FontWeight.SemiBold, Foreground = new SolidColorBrush(Color.Parse("#A3AFBF")) };
        var live = new TextBlock { Text = "live preview", FontSize = 11, Foreground = new SolidColorBrush(Color.Parse("#667386")) };
        var top = new DockPanel { Margin = new Thickness(4, 0, 4, 8) };
        DockPanel.SetDock(live, Avalonia.Controls.Dock.Right);
        top.Children.Add(live);
        top.Children.Add(label);
        _preview.Child = new StackPanel { Children = { top, grid } };
    }

    /// <summary>A tile in the panel's own look (dark, whatever Windows' theme).</summary>
    private static Control Tile(Bitmap? icon, string name, bool selected, string? glyph = null)
    {
        var art = icon is not null ? (Control)new Image { Source = icon, Width = 34, Height = 34 }
            : new TextBlock { Text = glyph ?? (name.Length > 0 ? name[..1].ToUpperInvariant() : "?"), FontFamily = glyph is null ? Avalonia.Media.FontFamily.Default : Ui.Glyph.Font, FontSize = glyph is null ? 18 : 22, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Width = 34, Height = 34, TextAlignment = TextAlignment.Center };
        var tile = new Border
        {
            Margin = new Thickness(3), Height = 76, CornerRadius = new CornerRadius(8), Background = new SolidColorBrush(Color.Parse("#1A222D")),
            BorderThickness = new Thickness(selected ? 2 : 0),
            Child = new StackPanel
            {
                Spacing = 6, VerticalAlignment = VerticalAlignment.Center,
                Children = { art, new TextBlock { Text = name, FontSize = 12, Foreground = new SolidColorBrush(Color.Parse("#E6EDF5")), HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 100 } },
            },
        };
        if (selected) tile.Bind(Border.BorderBrushProperty, tile.GetResourceObservable("AgentAccentBrush"));
        return tile;
    }

    private const string Columns = "20,40,1.3*,*,110,36";

    private void BuildList()
    {
        _list.Children.Clear();
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions(Columns), Margin = new Thickness(8, 4, 8, 4) };
        string[] names = ["", "", "Name", "Opens", "If running"];
        for (var i = 0; i < names.Length; i++)
        {
            var t = new TextBlock { Text = names[i], FontSize = 12, Opacity = 0.6 };
            Grid.SetColumn(t, i);
            head.Children.Add(t);
        }
        _list.Children.Add(head);
        var panel = _draft.Items.Where(l => l.OnPanel).ToList();
        var more = _draft.Items.Where(l => !l.OnPanel).ToList();
        var fit = LauncherDraft.Preview(_draft.Items).Tiles.Count;
        _list.Children.Add(GroupHeader(true, $"ON THE PANEL · {panel.Count}{(panel.Count > fit ? $" ({fit} fit)" : "")}", "In this order"));
        for (var i = 0; i < panel.Count; i++) _list.Children.Add(Row(panel[i], true, i));
        _list.Children.Add(GroupHeader(false, $"UNDER \"MORE\" · {more.Count}", "Drag here to hide from the panel"));
        for (var i = 0; i < more.Count; i++) _list.Children.Add(Row(more[i], false, i));
    }

    private Control GroupHeader(bool onPanel, string title, string hint)
    {
        var dock = new DockPanel { Margin = new Thickness(12, 10, 12, 4) };
        var h = new TextBlock { Text = hint, FontSize = 11, Opacity = 0.5 };
        DockPanel.SetDock(h, Avalonia.Controls.Dock.Right);
        dock.Children.Add(h);
        dock.Children.Add(new TextBlock { Text = title, FontSize = 11, FontWeight = FontWeight.SemiBold, Opacity = 0.7 });
        return new Border { Child = dock, Tag = new DropSlot(onPanel, 0, IsHeader: true), BorderThickness = new Thickness(0, 0, 0, 2), BorderBrush = Brushes.Transparent };
    }

    private sealed record DropSlot(bool OnPanel, int Position, bool IsHeader = false);

    private Control Row(Launcher l, bool onPanel, int position)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(Columns), Height = RowHeight };
        var grip = new TextBlock { Text = Glyphs.Grip, FontFamily = Ui.Glyph.Font, FontSize = 14, Opacity = 0.4, VerticalAlignment = VerticalAlignment.Center, Cursor = new Cursor(StandardCursorType.SizeAll) };
        ToolTip.SetTip(grip, "Drag to reorder, or between the groups");
        var icon = IconFor(l) is { } bmp ? (Control)new Image { Source = bmp, Width = 28, Height = 28 } : new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(6), Child = new TextBlock { Text = l.Name.Length > 0 ? l.Name[..1].ToUpperInvariant() : "?", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
        if (icon is Border mono) mono.Bind(Border.BackgroundProperty, mono.GetResourceObservable("AgentCard2Brush"));
        var name = new TextBlock { Text = l.Name, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 8, 0) };
        var opens = new TextBlock { Text = $"{l.Target} {l.Arguments}".Trim(), FontSize = 12, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 8, 0) };
        var running = new TextBlock { Text = IfRunningWords(l.IfRunning), FontSize = 12, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center };
        var menu = Ui.IconButton("More actions", Glyphs.More, () => { });
        menu.Flyout = RowMenu(l);
        Control[] cells = [grip, icon, name, opens, running, menu];
        for (var i = 0; i < cells.Length; i++) { Grid.SetColumn(cells[i], i); grid.Children.Add(cells[i]); }
        icon.VerticalAlignment = VerticalAlignment.Center;
        icon.HorizontalAlignment = HorizontalAlignment.Left;

        var row = new Border { Child = grid, Padding = new Thickness(8, 0), Margin = new Thickness(4, 0), CornerRadius = new CornerRadius(4), Tag = new DropSlot(onPanel, position), BorderThickness = new Thickness(0, 2, 0, 0), BorderBrush = Brushes.Transparent, Background = Brushes.Transparent };
        if (l.Id == _selected)
        {
            var accent = (this.FindResource("AgentAccentBrush") as ISolidColorBrush)?.Color ?? Colors.SteelBlue;
            row.Background = new SolidColorBrush(accent, 0.18);
        }
        row.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(row).Properties.IsLeftButtonPressed || e.Source is Visual v && IsInside(v, menu)) return;
            Select(l.Id);
            _pressId = l.Id;
            _pressAt = e.GetPosition(_list);
        };
        row.DoubleTapped += (_, _) => Test(l.Id);
        return row;
    }

    private static bool IsInside(Visual v, Visual container)
    {
        for (Visual? x = v; x is not null; x = x.GetVisualParent()) if (x == container) return true;
        return false;
    }

    internal LauncherDraft Draft => _draft;

    internal void Select(string id)
    {
        if (_selected == id) return;
        _selected = id;
        _typing = false;
        BuildList();
        BuildPreview();
        BuildDetails();
    }

    // ---- drag and drop (pointer based: rows have a known height)

    private void OnDragMove(object? sender, PointerEventArgs e)
    {
        if (_pressId is null) return;
        var at = e.GetPosition(_list);
        if (!_dragging)
        {
            if (Math.Abs(at.Y - _pressAt.Y) < 6) return;
            _dragging = true;
            e.Pointer.Capture(_list);
        }
        _drop = SlotAt(at.Y);
        ShowDrop();
    }

    private void OnDragEnd(object? sender, PointerReleasedEventArgs e)
    {
        if (_dragging && _pressId is { } id && _drop is { } d)
        {
            // Within the same group, a slot below the dragged row counts one less (the row itself leaves its place).
            var i = _draft.IndexOf(id);
            var l = _draft.Items[i];
            var current = _draft.Items.Take(i).Count(x => x.OnPanel == l.OnPanel);
            var position = d.OnPanel == l.OnPanel && d.Position > current ? d.Position - 1 : d.Position;
            EndDrag();
            _draft.Move(id, d.OnPanel, position);
            return;
        }
        EndDrag();
    }

    private void EndDrag()
    {
        _pressId = null;
        _dragging = false;
        _drop = null;
        ShowDrop();
    }

    /// <summary>The slot under the pointer: before the row it's in the top half of, after it in the bottom half; a group header means that group's start.</summary>
    private (bool OnPanel, int Position)? SlotAt(double y)
    {
        (bool, int)? last = null;
        foreach (var child in _list.Children)
        {
            if (child.Tag is not DropSlot s) continue;
            var b = child.Bounds;
            if (s.IsHeader)
            {
                if (y < b.Bottom) return last ?? (s.OnPanel, 0);
                last = (s.OnPanel, 0);
                continue;
            }
            if (y < b.Top + b.Height / 2) return (s.OnPanel, s.Position);
            last = (s.OnPanel, s.Position + 1);
        }
        return last;
    }

    private void ShowDrop()
    {
        var accent = this.FindResource("AgentAccentBrush") as IBrush ?? Brushes.SteelBlue;
        foreach (var child in _list.Children)
        {
            if (child is not Border b || b.Tag is not DropSlot s) continue;
            b.BorderBrush = Brushes.Transparent;
            if (_drop is { } d && d.OnPanel == s.OnPanel)
            {
                if (s.IsHeader && d.Position == 0 && !HasRows(s.OnPanel)) b.BorderBrush = accent; // empty group: under its header
                else if (!s.IsHeader && s.Position == d.Position) b.BorderBrush = accent;     // before this row
                else if (!s.IsHeader && s.Position + 1 == d.Position && IsLastIn(s.OnPanel, s.Position)) { b.BorderThickness = new Thickness(0, 2, 0, 2); b.BorderBrush = accent; continue; }
            }
            if (!s.IsHeader) b.BorderThickness = new Thickness(0, 2, 0, 0);
        }
    }

    private bool HasRows(bool onPanel) => _draft.Items.Any(l => l.OnPanel == onPanel);
    private bool IsLastIn(bool onPanel, int position) => _draft.Items.Count(l => l.OnPanel == onPanel) == position + 1;

    // ---- details

    private void BuildDetails()
    {
        _typing = false;
        var i = _selected is null ? -1 : _draft.IndexOf(_selected);
        if (i < 0) { _details.Content = Ui.Caption("Choose a launcher to edit it."); return; }
        var l = _draft.Items[i];
        var id = l.Id;
        Launcher Current() => _draft.Items[_draft.IndexOf(id)];
        void Edit(Func<Launcher, Launcher> change, string? field = null)
        {
            _typing = field is not null;
            _draft.Update(id, change, field);
            _typing = false;
        }

        var bigIcon = new ContentControl { Width = 56, Height = 56, Content = IconFor(l) is { } b ? new Image { Source = b, Width = 48, Height = 48 } : null };
        var title = new TextBlock { Text = l.Name, FontSize = 16, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        var kind = Ui.Caption($"{LauncherDraft.KindWords(LauncherDraft.Kind(l.Target))} · {l.Target}");
        kind.TextWrapping = TextWrapping.NoWrap;
        kind.TextTrimming = TextTrimming.CharacterEllipsis;

        var name = new TextBox { Text = l.Name };
        name.TextChanged += (_, _) => { Edit(x => x with { Name = name.Text ?? "" }, "name"); title.Text = name.Text; };
        var target = new TextBox { Text = l.Target };
        target.TextChanged += (_, _) => Edit(x => x with { Target = target.Text ?? "" }, "target");
        target.LostFocus += (_, _) => { kind.Text = $"{LauncherDraft.KindWords(LauncherDraft.Kind(Current().Target))} · {Current().Target}"; RefreshIcon(bigIcon, Current()); };
        var browse = Ui.Button("Browse…", async () =>
        {
            if (await PickProgramAsync() is { } path) { target.Text = path; RefreshIcon(bigIcon, Current()); }
        });
        browse.Margin = new Thickness(8, 0, 0, 0);
        var targetRow = new DockPanel { Children = { browse, target } };
        DockPanel.SetDock(browse, Avalonia.Controls.Dock.Right);
        var args = new TextBox { Text = l.Arguments ?? "" };
        args.TextChanged += (_, _) => Edit(x => x with { Arguments = string.IsNullOrWhiteSpace(args.Text) ? null : args.Text }, "args");

        var segment = Segmented(["Open another", "Bring to front", "Nothing"], (int)l.IfRunning, k => Edit(x => x with { IfRunning = (IfRunning)k }));

        var iconSmall = new ContentControl { Width = 28, Height = 28 };
        var iconText = Ui.Caption("");
        Button iconReset = null!;
        var iconChange = Ui.Button("Change…", async () =>
        {
            if (await PickImageAsync() is { } png) { Edit(x => x with { Icon = png }); ShowIcon(); RefreshIcon(bigIcon, Current()); }
        });
        iconReset = Ui.Button("Use its own", () => { Edit(x => x with { Icon = null }); ShowIcon(); RefreshIcon(bigIcon, Current()); });
        void ShowIcon()
        {
            var c = Current();
            iconSmall.Content = IconFor(c) is { } b2 ? new Image { Source = b2, Width = 24, Height = 24 } : null;
            iconText.Text = c.Icon is { } p ? Path.GetFileName(p) : "Its own icon";
            iconReset.IsVisible = c.Icon is not null;
        }
        ShowIcon();
        foreach (var b2 in new[] { iconChange, iconReset }) b2.Margin = new Thickness(0);
        iconText.VerticalAlignment = VerticalAlignment.Center;
        var iconRow = new DockPanel { Children = { iconSmall } };
        var iconButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { iconChange, iconReset } };
        DockPanel.SetDock(iconSmall, Avalonia.Controls.Dock.Left);
        DockPanel.SetDock(iconButtons, Avalonia.Controls.Dock.Right);
        iconRow.Children.Add(iconButtons);
        iconText.Margin = new Thickness(8, 0);
        iconRow.Children.Add(iconText);

        var workDir = new TextBox { Text = l.WorkingDirectory ?? "", PlaceholderText = "Empty: the program's own folder" };
        workDir.TextChanged += (_, _) => Edit(x => x with { WorkingDirectory = string.IsNullOrWhiteSpace(workDir.Text) ? null : workDir.Text }, "workdir");
        var advanced = new Expander
        {
            Header = "Advanced",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Content = new StackPanel { Spacing = 6, Children = { Field("Start in", workDir), Ui.Caption($"Id {id}: what the panel sends") } },
        };

        var result = Ui.Caption("");
        result.VerticalAlignment = VerticalAlignment.Center;
        var test = Ui.Button("Test", () => result.Text = TestResult(Current(), result));
        test.Content = Ui.IconLabel(Glyphs.Play, "Test");
        test.Margin = new Thickness(0);
        var remove = Ui.Button("Remove", () =>
        {
            var at = _draft.IndexOf(id);
            _draft.Remove(id);
            _selected = _draft.Items.Count == 0 ? null : _draft.Items[Math.Min(at, _draft.Items.Count - 1)].Id;
            BuildDetails();
        });
        remove.Content = Ui.IconLabel(Glyphs.Delete, "Remove");
        remove.Background = Brushes.Transparent;
        remove.Foreground = new SolidColorBrush(Ui.ToneColor(StatusTone.Bad));
        remove.Margin = new Thickness(0);
        var actions = new DockPanel { Children = { remove } };
        DockPanel.SetDock(remove, Avalonia.Controls.Dock.Right);
        actions.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { test, result } });

        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 8), Children = { bigIcon } };
        DockPanel.SetDock(bigIcon, Avalonia.Controls.Dock.Left);
        head.Children.Add(new StackPanel { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Children = { title, kind } });
        _details.Content = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                head,
                Field("Name on the panel", name),
                Field("Opens", targetRow),
                Field("Arguments (optional)", args),
                Field("If it's already running", segment),
                Field("Icon", iconRow),
                advanced,
                actions,
            },
        };
    }

    private void RefreshIcon(ContentControl host, Launcher l) =>
        host.Content = IconFor(l, now: true) is { } b ? new Image { Source = b, Width = 48, Height = 48 } : null;

    private static Control Field(string label, Control input) => new StackPanel { Spacing = 4, Children = { new TextBlock { Text = label, FontSize = 12, Opacity = 0.8 }, input } };

    private static Control Segmented(string[] options, int selected, Action<int> picked)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 0 };
        var buttons = new List<ToggleButton>();
        for (var i = 0; i < options.Length; i++)
        {
            var k = i;
            var b = new ToggleButton
            {
                Content = options[i], IsChecked = i == selected, FontSize = 12, Padding = new Thickness(10, 5),
                CornerRadius = i == 0 ? new CornerRadius(4, 0, 0, 4) : i == options.Length - 1 ? new CornerRadius(0, 4, 4, 0) : new CornerRadius(0),
            };
            b.Click += (_, _) =>
            {
                foreach (var o in buttons) o.IsChecked = o == b;
                picked(k);
            };
            buttons.Add(b);
            row.Children.Add(b);
        }
        return row;
    }

    private static string IfRunningWords(IfRunning r) => r switch
    {
        IfRunning.Activate => "Bring to front",
        IfRunning.Ignore => "Nothing",
        _ => "Open another",
    };

    private string TestResult(Launcher l, TextBlock result)
    {
        var r = _shell.Run(l);
        result.Foreground = new SolidColorBrush(Ui.ToneColor(r.Ok ? StatusTone.Ok : StatusTone.Bad));
        result.Opacity = 1;
        return r.Ok ? r.Message ?? $"Opened {l.Name}" : r.Message ?? r.Outcome.ToString();
    }

    private void Test(string id)
    {
        var i = _draft.IndexOf(id);
        if (i >= 0) _shell.Run(_draft.Items[i]);
    }

    // ---- menus

    private MenuFlyout AddMenu()
    {
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        menu.Items.Add(MenuItem(Glyphs.Apps, "An app from the Start menu…", "Store apps and installed programs", () => _ = AddAppAsync()));
        menu.Items.Add(MenuItem(Glyphs.Program, "A program or shortcut…", "Browse for an .exe or .lnk", () => _ = AddProgramAsync()));
        menu.Items.Add(MenuItem(Glyphs.Link, "A website or app link…", "https://…, zoommtg://…", () => _ = AddLinkAsync()));
        menu.Items.Add(MenuItem(Glyphs.Folder, "A folder…", null, () => _ = AddFolderAsync()));
        return menu;
    }

    private MenuFlyout RowMenu(Launcher l)
    {
        var menu = new MenuFlyout();
        menu.Items.Add(MenuItem(Glyphs.Play, "Test", null, () => Test(l.Id)));
        menu.Items.Add(MenuItem(Glyphs.Up, "Move up", null, () => _draft.MoveBy(l.Id, -1)));
        menu.Items.Add(MenuItem(Glyphs.Down, "Move down", null, () => _draft.MoveBy(l.Id, 1)));
        menu.Items.Add(l.OnPanel
            ? MenuItem(Glyphs.More, "Move under More", null, () => _draft.Move(l.Id, false, 0))
            : MenuItem(Glyphs.Pin, "Put on the panel", null, () => _draft.Move(l.Id, true, int.MaxValue)));
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuItem(Glyphs.Delete, "Remove", null, () =>
        {
            _draft.Remove(l.Id);
            if (_selected == l.Id) { _selected = _draft.Items.FirstOrDefault()?.Id; BuildDetails(); }
        }));
        return menu;
    }

    private static MenuItem MenuItem(string glyph, string text, string? detail, Action click)
    {
        var header = new StackPanel { Children = { new TextBlock { Text = text } } };
        if (detail is not null) header.Children.Add(new TextBlock { Text = detail, FontSize = 11, Opacity = 0.65 });
        var item = new MenuItem { Header = header, Icon = new TextBlock { Text = glyph, FontFamily = Ui.Glyph.Font, FontSize = 16 } };
        item.Click += (_, _) => click();
        return item;
    }

    // ---- adding

    private void Added(Launcher l)
    {
        _selected = l.Id;
        BuildDetails();
    }

    private async Task AddAppAsync()
    {
        if (await new AppPickerDialog().ShowDialog<StartMenuApp?>(Owner) is { } app) Added(_draft.Add(app.Name, app.Target));
    }

    private async Task AddProgramAsync()
    {
        if (await PickProgramAsync() is { } path) Added(_draft.Add(Path.GetFileNameWithoutExtension(path), path));
    }

    private async Task AddLinkAsync()
    {
        if (await new LinkDialog().ShowDialog<string?>(Owner) is { } url) Added(_draft.Add(LauncherDraft.LinkName(url), url));
    }

    private async Task AddFolderAsync()
    {
        var folders = await Owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Add a folder", AllowMultiple = false });
        if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path)
            Added(_draft.Add(new DirectoryInfo(path).Name is { Length: > 0 } n ? n : path, path));
    }

    private async Task<string?> PickProgramAsync()
    {
        var files = await Owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose a program or shortcut",
            AllowMultiple = false,
            SuggestedStartLocation = await Owner.StorageProvider.TryGetFolderFromPathAsync(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu)),
            FileTypeFilter = [new FilePickerFileType("Programs and shortcuts") { Patterns = ["*.exe", "*.lnk"] }, FilePickerFileTypes.All],
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    private async Task<string?> PickImageAsync()
    {
        var files = await Owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose an icon",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Images") { Patterns = ["*.png", "*.ico", "*.jpg"] }],
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    private Window Owner => (Window)TopLevel.GetTopLevel(this)!;

    // ---- icons: the same PNGs the panel gets, cached by what they're drawn from

    private Bitmap? IconFor(Launcher l, bool now = false)
    {
        var key = IconExtractor.Key(l);
        if (_icons.TryGetValue(key, out var cached)) return cached;
        if (now || _icons.Count < 64 && !_typing) return Load(l, key);
        _iconQueue.Add(l.Id);
        _iconTimer.Stop();
        _iconTimer.Start();
        return null;
    }

    private Bitmap? Load(Launcher l, string key)
    {
        Bitmap? bitmap = null;
        try
        {
            if (IconExtractor.Extract(l) is { } png) bitmap = new Bitmap(new MemoryStream(png));
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException) { }
        _icons[key] = bitmap;
        return bitmap;
    }

    private void LoadIcons()
    {
        _iconTimer.Stop();
        var ids = _iconQueue.ToList();
        _iconQueue.Clear();
        var any = false;
        foreach (var id in ids)
        {
            var i = _draft.IndexOf(id);
            if (i < 0) continue;
            var l = _draft.Items[i];
            if (_icons.ContainsKey(IconExtractor.Key(l))) continue;
            Load(l, IconExtractor.Key(l));
            any = true;
        }
        if (any) { BuildList(); BuildPreview(); }
    }
}

/// <summary>Pick an app from the Start menu (agent design 08 § C), with a search box and icons that load as you look.</summary>
internal sealed class AppPickerDialog : AgentDialog
{
    private readonly TextBox _search = new() { PlaceholderText = "Search apps" };
    private readonly ListBox _list = new() { Height = 380 };
    private readonly Button _use;
    private readonly Dictionary<string, Bitmap?> _icons = [];
    private readonly DispatcherTimer _iconTimer = new() { Interval = TimeSpan.FromMilliseconds(30) };
    private readonly Queue<(StartMenuApp App, ContentControl Host)> _pending = new();
    private List<StartMenuApp> _apps = [];
    private List<StartMenuApp> _running = [];

    public AppPickerDialog() : base("Pick an app", 520)
    {
        Body.Children.Add(_search);
        Body.Children.Add(_list);
        Body.Children.Add(Ui.Caption("Everything in the Start menu: installed programs and Store apps."));
        AddButton("Cancel", () => Close(null));
        _use = AddButton("Choose an app", () => Close(Selected), accent: true);
        _use.IsEnabled = false;
        _list.SelectionChanged += (_, _) =>
        {
            _use.IsEnabled = Selected is not null;
            _use.Content = Selected is { } a ? $"Use {Trim(a.Name)}" : "Choose an app";
        };
        _list.DoubleTapped += (_, _) => { if (Selected is not null) Close(Selected); };
        _search.TextChanged += (_, _) => Fill();
        _search.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Down && _list.ItemCount > 0) { _list.SelectedIndex = Math.Min(_list.SelectedIndex + 1, _list.ItemCount - 1); e.Handled = true; }
            else if (e.Key == Key.Enter && Selected is not null) Close(Selected);
        };
        _iconTimer.Tick += (_, _) => LoadSome();
        _list.Items.Add(new ListBoxItem { Content = "Reading the Start menu…", IsEnabled = false });
        Opened += (_, _) =>
        {
            _search.Focus();
            // Shell COM on the UI (STA) thread, after the window has painted.
            Dispatcher.UIThread.Post(() => { _running = Running(); _apps = AppPickerForm.Enumerate(); Fill(); }, DispatcherPriority.Background);
        };
        Closed += (_, _) => _iconTimer.Stop();
    }

    private static string Trim(string s) => s.Length > 28 ? s[..27] + "…" : s;

    private StartMenuApp? Selected => (_list.SelectedItem as ListBoxItem)?.Tag as StartMenuApp;

    private void Fill()
    {
        var words = (_search.Text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        _list.Items.Clear();
        _pending.Clear();
        bool Hit(StartMenuApp a) => words.All(w => a.Name.Contains(w, StringComparison.OrdinalIgnoreCase));
        var running = _running.Where(Hit).ToList();
        if (running.Count > 0) _list.Items.Add(new ListBoxItem { Content = new TextBlock { Text = "RUNNING NOW", FontSize = 11, FontWeight = FontWeight.SemiBold, Opacity = 0.6 }, IsEnabled = false });
        foreach (var app in running) Add(app);
        if (running.Count > 0) _list.Items.Add(new ListBoxItem { Content = new TextBlock { Text = "START MENU", FontSize = 11, FontWeight = FontWeight.SemiBold, Opacity = 0.6 }, IsEnabled = false });
        foreach (var app in _apps.Where(Hit).Take(300)) Add(app);
        _list.SelectedItem = _list.Items.OfType<ListBoxItem>().FirstOrDefault(i => i.Tag is StartMenuApp);
        if (_pending.Count > 0) _iconTimer.Start();
    }

    /// <summary>Apps with a window open now (agent design 08 § C: running apps first), launched by their exe.</summary>
    private static List<StartMenuApp> Running()
    {
        var own = Environment.ProcessId;
        var (windows, _) = new DeskDashboard.KvmAgent.Panels.Win32WindowSystem().Scan();
        return windows.Where(w => w.ProcessId != own && w.Title.Length > 0 && w.PackageFamily is null)
            .Select(w => RunningApps.ExePath(w.ProcessId)).OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(exe => new StartMenuApp(System.Diagnostics.FileVersionInfo.GetVersionInfo(exe).FileDescription is { Length: > 0 } d ? d : Path.GetFileNameWithoutExtension(exe), exe))
            .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private void Add(StartMenuApp app)
    {
        {
            var host = new ContentControl { Width = 24, Height = 24 };
            if (_icons.TryGetValue(app.Target, out var b)) host.Content = b is null ? null : new Image { Source = b };
            else _pending.Enqueue((app, host));
            _list.Items.Add(new ListBoxItem
            {
                Tag = app,
                Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { host, new TextBlock { Text = app.Name, VerticalAlignment = VerticalAlignment.Center } } },
            });
        }
    }

    private void LoadSome()
    {
        for (var i = 0; i < 4 && _pending.Count > 0; i++)
        {
            var (app, host) = _pending.Dequeue();
            if (!_icons.TryGetValue(app.Target, out var b))
            {
                b = null;
                try
                {
                    if (IconExtractor.Extract(new Launcher { Id = "x", Name = app.Name, Target = app.Target }) is { } png) b = new Bitmap(new MemoryStream(png));
                }
                catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException) { }
                _icons[app.Target] = b;
            }
            host.Content = b is null ? null : new Image { Source = b };
        }
        if (_pending.Count == 0) _iconTimer.Stop();
    }
}

/// <summary>Add a website or app link: checks the address as you type.</summary>
internal sealed class LinkDialog : AgentDialog
{
    public LinkDialog() : base("Add a link", 480)
    {
        var box = new TextBox { PlaceholderText = "https://… or zoommtg://…" };
        var problem = Ui.Caption("A web address, or an app's link such as zoommtg:// or slack://.");
        Body.Children.Add(box);
        Body.Children.Add(problem);
        AddButton("Cancel", () => Close(null));
        var add = AddButton("Add link", () => Close(box.Text!.Trim()), accent: true);
        add.IsEnabled = false;
        box.TextChanged += (_, _) =>
        {
            var p = LauncherDraft.LinkProblem(box.Text ?? "");
            add.IsEnabled = p is null;
            problem.Text = p is null ? $"Adds \"{LauncherDraft.LinkName(box.Text!)}\"" : p;
        };
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter && add.IsEnabled) Close(box.Text!.Trim()); };
        Opened += (_, _) => box.Focus();
    }
}
