using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DeskDashboard.Contracts;
using DeskDashboard.KvmAgent.Actions;
using DeskDashboard.KvmAgent.Launchers;
using DeskDashboard.KvmAgent.Panels;
using DeskDashboard.KvmAgent.Settings;
// WinForms (still referenced until 8.10) brings a global using System.Windows.Forms; these names mean Avalonia's here.
using Button = Avalonia.Controls.Button;
using CheckBox = Avalonia.Controls.CheckBox;
using ComboBox = Avalonia.Controls.ComboBox;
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
using Key = Avalonia.Input.Key;
using Bitmap = Avalonia.Media.Imaging.Bitmap;
using MenuItem = Avalonia.Controls.MenuItem;
using Point = Avalonia.Point;
using Path = System.IO.Path;
using NumericUpDown = Avalonia.Controls.NumericUpDown;
using SplitButton = Avalonia.Controls.SplitButton;

namespace DeskDashboard.KvmAgent.Ui;

/// <summary>The panel's own icons ("mic-off" → its geometry), read from the panel's Icons.axaml embedded in the agent.</summary>
internal static class PanelIconSet
{
    public static IReadOnlyDictionary<string, Geometry> Icons { get; } = Load();

    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["screen"] = "share", ["people"] = "users", ["camera"] = "video",
    };

    public static Geometry? Find(string? name) =>
        name is null ? null : Icons.TryGetValue(Aliases.GetValueOrDefault(name, name), out var g) ? g : null;

    private static Dictionary<string, Geometry> Load()
    {
        var result = new Dictionary<string, Geometry>(StringComparer.OrdinalIgnoreCase);
        using var stream = typeof(PanelIconSet).Assembly.GetManifestResourceStream("PanelIcons.axaml");
        if (stream is null) return result;
        var text = new StreamReader(stream).ReadToEnd();
        var start = text.IndexOf("Context panels", StringComparison.Ordinal); // the names panels.json uses
        if (start < 0) return result;
        var doc = XDocument.Parse(text);
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var after = false;
        foreach (var node in doc.Root!.Nodes())
        {
            if (node is XComment c && c.Value.Contains("Context panels", StringComparison.Ordinal)) { after = true; continue; }
            if (!after || node is not XElement e || e.Attribute(x + "Key")?.Value is not { } key || !key.StartsWith("Icon", StringComparison.Ordinal)) continue;
            try { result[Kebab(key[4..])] = StreamGeometry.Parse(e.Value.Trim()); }
            catch (FormatException) { }
        }
        return result;
    }

    /// <summary>"MicOff" → "mic-off".</summary>
    public static string Kebab(string pascal) => Regex.Replace(pascal, "(?<!^)([A-Z])", "-$1").ToLowerInvariant();

    /// <summary>A 24×24 stroke icon, drawn like the panel draws it.</summary>
    public static Control Draw(Geometry g, IBrush stroke, double size = 24) => new Viewbox
    {
        Width = size, Height = size,
        Child = new Canvas
        {
            Width = 24, Height = 24,
            Children = { new Avalonia.Controls.Shapes.Path { Data = g, Stroke = stroke, StrokeThickness = 2, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round } },
        },
    };
}

/// <summary>
/// Panels (agent design 04, Phase 8.5): the context panels that slide in on the panel while an app is in use. A
/// profile list; for the chosen profile, its buttons on a live preview in the panel's look (click to edit, drag to
/// reorder) with an editor that speaks in tasks, "When it shows" with a live match check, and "Panel details".
/// </summary>
internal sealed class PanelsPage : UserControl, IEditingPage
{
    private static readonly IBrush PanelBg = new SolidColorBrush(Color.Parse("#0B0F14"));
    private static readonly IBrush TileBg = new SolidColorBrush(Color.Parse("#1A222D"));
    private static readonly IBrush TileText = new SolidColorBrush(Color.Parse("#E6EDF5"));
    private static readonly IBrush Faint = new SolidColorBrush(Color.Parse("#667386"));
    private static readonly IBrush Danger = new SolidColorBrush(Color.Parse("#FF6B6B"));
    private static readonly IBrush Positive = new SolidColorBrush(Color.Parse("#4CAF50"));

    private readonly IAgentUiHost _host;
    private readonly PanelStore _store;
    private readonly PanelService _service;
    private readonly LauncherStore? _launchers;
    private readonly PanelDraft _draft;
    private readonly TextBox _filter = new() { PlaceholderText = "Filter" };
    private readonly StackPanel _profiles = new();
    private readonly ContentControl _right = new();
    private readonly Border _saveBar = new() { IsVisible = false, Padding = new Thickness(24, 10), BorderThickness = new Thickness(0, 1, 0, 0) };
    private readonly TextBlock _saveTitle = new() { FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _saveDetail = new() { FontSize = 12, Opacity = 0.75, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _saveProblem = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private readonly Button _undo;
    private readonly DispatcherTimer _checkTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly Dictionary<string, Bitmap?> _pngIcons = [];
    private string? _profileId;
    private string? _buttonId;
    private string _tab = "buttons";
    private string _previewTab = "";
    private bool _typing;
    private bool _diskChanged;
    private Border? _matchBar;

    // drag on the preview
    private string? _pressButton;
    private Point _pressAt;
    private bool _dragging;

    public PanelsPage(IAgentUiHost host, PanelStore store, PanelService service, LauncherStore? launchers)
    {
        _host = host;
        _store = store;
        _service = service;
        _launchers = launchers;
        _draft = new PanelDraft(store.Profiles);
        _profileId = _draft.Items.FirstOrDefault()?.Id;
        _buttonId = FirstButton();

        var add = new SplitButton { Content = Ui.IconLabel(Glyphs.Add, "New"), Classes = { "accent" }, Flyout = AddMenu() };
        ToolTip.SetTip(add, "From a running app; the arrow has a blank panel and the templates");
        add.Click += async (_, _) => await AddFromRunningAppAsync();
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(add, Avalonia.Controls.Dock.Right);
        add.Margin = new Thickness(8, 0, 0, 0);
        top.Children.Add(add);
        top.Children.Add(_filter);
        _filter.TextChanged += (_, _) => BuildProfiles();
        var profilesCard = Ui.Card(_profiles);
        profilesCard.Padding = new Thickness(0, 4);
        var left = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                top, profilesCard,
                Ui.Caption("When several match, the higher priority wins. Matching happens on this PC; the panel sees only labels and icons."),
            },
        };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("250,20,*") };
        grid.Children.Add(left);
        Grid.SetColumn(_right, 2);
        grid.Children.Add(_right);
        Content = new StackPanel
        {
            Children =
            {
                new TextBlock { Text = "Panels", FontSize = 28, FontWeight = FontWeight.SemiBold },
                Ui.Caption("The buttons that slide in on the panel while an app is in use."),
                new Border { Height = 12 },
                grid,
            },
        };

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
        _service.ActiveChanged += (_, _) => Dispatcher.UIThread.Post(BuildProfiles);
        _checkTimer.Tick += (_, _) => UpdateMatch();
        AttachedToVisualTree += (_, _) => _checkTimer.Start();
        DetachedFromVisualTree += (_, _) => _checkTimer.Stop();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.S && e.KeyModifiers.HasFlag(KeyModifiers.Control)) { Save(); e.Handled = true; }
            else if (e.Key == Key.Z && e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Source is not TextBox) { _draft.Undo(); e.Handled = true; }
        };
        Refresh();
    }

    // ---- IEditingPage

    public bool Dirty => _draft.Dirty;
    public string What => "Panels";
    public string Summary => string.Join(" · ", _draft.Changes());
    public Control SaveBar => _saveBar;

    public bool Save()
    {
        if (!_draft.Dirty) return true;
        if (_draft.Items.FirstOrDefault(p => string.IsNullOrWhiteSpace(p.Match.Process)) is { } noApp)
        {
            Problem($"{noApp.Name}: choose the app it's for (When it shows).");
            return false;
        }
        try
        {
            _store.Save(_draft.Items);
            _draft.MarkSaved();
            _diskChanged = false;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Problem(ex is InvalidOperationException ? Friendly(ex.Message) : $"Couldn't save: {ex.Message}");
            return false;
        }
    }

    /// <summary>The validator speaks in ids; name the profile and button instead.</summary>
    private string Friendly(string message)
    {
        foreach (var p in _draft.Items)
        {
            message = message.Replace($"Profile '{p.Id}'", p.Name, StringComparison.Ordinal);
            foreach (var (_, b) in PanelDraft.Buttons(p)) message = message.Replace($"button '{b.Id}'", $"› {b.Label}", StringComparison.Ordinal);
        }
        return message.Replace(": › ", " › ", StringComparison.Ordinal);
    }

    public void Revert()
    {
        _diskChanged = false;
        _draft.Reset(_store.Profiles);
        if (_profileId is not null && _draft.IndexOf(_profileId) < 0) _profileId = _draft.Items.FirstOrDefault()?.Id;
        if (_buttonId is not null && Button(_buttonId) is null) _buttonId = FirstButton();
        BuildRight();
    }

    private void Problem(string text)
    {
        _saveProblem.Text = text;
        _saveProblem.Foreground = new SolidColorBrush(Ui.ToneColor(StatusTone.Bad));
    }

    private void OnStoreChanged()
    {
        if (_draft.SameAsSaved(_store.Profiles)) return;
        if (!_draft.Dirty) { Revert(); return; }
        _diskChanged = true;
        Refresh();
    }

    // ---- state helpers

    private PanelProfile? Profile => _profileId is null ? null : _draft.Find(_profileId);

    private (string Group, PanelButton Button)? Button(string id) =>
        Profile is { } p && PanelDraft.Buttons(p).FirstOrDefault(x => x.Button.Id == id) is { Button: not null } b ? b : null;

    private string? FirstButton() => Profile is { } p ? PanelDraft.Buttons(p).FirstOrDefault().Button?.Id : null;

    // ---- building

    private void Refresh()
    {
        BuildProfiles();
        if (!_typing) BuildRight();
        else RefreshPreviewOnly();
        var changes = _draft.Changes();
        _saveBar.IsVisible = _draft.Dirty || _diskChanged;
        _saveTitle.Text = _draft.Dirty ? $"{changes.Count} unsaved change{(changes.Count == 1 ? "" : "s")} in Panels" : "Panels";
        _saveDetail.Text = string.Join(" · ", changes);
        _undo.IsEnabled = _draft.CanUndo;
        _saveProblem.Text = _diskChanged ? $"{PanelStore.FileName} changed on disk: Revert to load it, or Save to keep yours." : "";
        _saveProblem.Foreground = new SolidColorBrush(Ui.ToneColor(StatusTone.Warn));
    }

    private void BuildProfiles()
    {
        _profiles.Children.Clear();
        var words = (_filter.Text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var active = _service.Active?.Id;
        foreach (var p in _draft.Items.Where(p => words.All(w => p.Name.Contains(w, StringComparison.OrdinalIgnoreCase) || p.Match.Process.Contains(w, StringComparison.OrdinalIgnoreCase))))
        {
            var id = p.Id;
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
            text.Children.Add(new TextBlock { Text = p.Name, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            text.Children.Add(new TextBlock { Text = PanelDraft.When(p), FontSize = 12, Opacity = 0.7, TextTrimming = TextTrimming.CharacterEllipsis });
            var row = new DockPanel();
            var mono = Monogram(p.Name, 32);
            DockPanel.SetDock(mono, Avalonia.Controls.Dock.Left);
            row.Children.Add(mono);
            if (string.Equals(id, active, StringComparison.OrdinalIgnoreCase) && !_draft.Dirty)
            {
                var pill = Ui.Pill("Active", StatusTone.Ok);
                DockPanel.SetDock(pill, Avalonia.Controls.Dock.Right);
                row.Children.Add(pill);
            }
            row.Children.Add(text);
            var item = new Border { Child = row, Padding = new Thickness(10, 8), Margin = new Thickness(4, 0), CornerRadius = new CornerRadius(4), Background = Brushes.Transparent };
            if (id == _profileId) item.Background = new SolidColorBrush(AccentColor, 0.18);
            item.PointerPressed += (_, e) =>
            {
                if (e.GetCurrentPoint(item).Properties.IsLeftButtonPressed) SelectProfile(id);
            };
            item.ContextFlyout = ProfileMenu(p);
            _profiles.Children.Add(item);
        }
        if (_profiles.Children.Count == 0)
            _profiles.Children.Add(new Border { Padding = new Thickness(12), Child = Ui.Caption(_draft.Items.Count == 0 ? "No panels yet." : "Nothing matches the filter.") });
    }

    internal void SelectProfile(string id)
    {
        if (id == _profileId) return;
        _profileId = id;
        _buttonId = FirstButton();
        _previewTab = "";
        BuildProfiles();
        BuildRight();
    }

    internal PanelDraft Draft => _draft;

    internal void ShowTab(string tab)
    {
        _tab = tab;
        BuildRight();
    }

    private Color AccentColor => (this.FindResource("AgentAccentBrush") as ISolidColorBrush)?.Color ?? Colors.SteelBlue;

    /// <summary>The app's letter on a colour from its name (profiles carry no icon of their own).</summary>
    private static Control Monogram(string name, double size)
    {
        var hue = (uint)name.Aggregate(17, (h, c) => h * 31 + c) % 360;
        return new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(size / 4),
            Background = new SolidColorBrush(Hsl(hue, 0.55, 0.42)),
            Child = new TextBlock { Text = name.Length > 0 ? name[..1].ToUpperInvariant() : "?", Foreground = Brushes.White, FontWeight = FontWeight.SemiBold, FontSize = size * 0.45, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
    }

    private static Color Hsl(double h, double s, double l)
    {
        var c = (1 - Math.Abs(2 * l - 1)) * s;
        var x = c * (1 - Math.Abs(h / 60 % 2 - 1));
        var m = l - c / 2;
        var (r, g, b) = h < 60 ? (c, x, 0d) : h < 120 ? (x, c, 0d) : h < 180 ? (0d, c, x) : h < 240 ? (0d, x, c) : h < 300 ? (x, 0d, c) : (c, 0d, x);
        return Color.FromRgb((byte)((r + m) * 255), (byte)((g + m) * 255), (byte)((b + m) * 255));
    }

    private void BuildRight()
    {
        _typing = false;
        _matchBar = null;
        if (Profile is not { } p) { _right.Content = Empty(); return; }
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        var mono = Monogram(p.Name, 40);
        DockPanel.SetDock(mono, Avalonia.Controls.Dock.Left);
        header.Children.Add(mono);
        header.Children.Add(new StackPanel
        {
            Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = p.Name, FontSize = 22, FontWeight = FontWeight.SemiBold },
                Ui.Caption($"{PanelDraft.WhenSentence(p)} · {PanelDraft.Buttons(p).Count} buttons"),
            },
        });
        var tabs = Segmented([("buttons", "Buttons"), ("when", "When it shows"), ("details", "Panel details")], _tab, t => { _tab = t; BuildRight(); });
        tabs.Margin = new Thickness(0, 0, 0, 14);
        var body = _tab switch { "when" => WhenTab(p), "details" => DetailsTab(p), _ => ButtonsTab(p) };
        _right.Content = new StackPanel { Children = { header, tabs, body } };
        if (_tab == "when") UpdateMatch();
    }

    private Control Empty()
    {
        var fromApp = Ui.Button("From a running app", AddFromRunningAppAsync);
        fromApp.Classes.Add("accent");
        var templates = new Button { Content = "From a template" };
        templates.Flyout = AddMenu();
        return Ui.Card(new StackPanel
        {
            Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 32),
            Children =
            {
                new TextBlock { Text = "No context panels yet", FontSize = 16, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center },
                new TextBlock { Text = "A panel is a set of buttons that slides in on the panel while an app is in use: Mute and Leave for Zoom, cheat codes for a game.", TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxWidth = 460, Opacity = 0.75 },
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Spacing = 8, Margin = new Thickness(0, 8, 0, 0), Children = { fromApp, templates } },
            },
        });
    }

    // ---- Buttons tab

    // New for every build of the tab: a control can have only one parent, and the old tab may still hold the last ones.
    private ContentControl _preview = new();
    private StackPanel _buttonList = new();

    private Control ButtonsTab(PanelProfile p)
    {
        _preview = new ContentControl();
        _buttonList = new StackPanel();
        BuildPreview(p);
        BuildButtonList(p);
        var listCard = Ui.Card(_buttonList);
        listCard.Padding = new Thickness(0, 4);
        var left = new StackPanel { Spacing = 12, Children = { _preview, listCard } };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,16,330") };
        grid.Children.Add(left);
        var editor = Ui.Card(ButtonEditor(p));
        editor.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumn(editor, 2);
        grid.Children.Add(editor);
        return grid;
    }

    private void RefreshPreviewOnly()
    {
        if (Profile is not { } p || _tab != "buttons") return;
        BuildPreview(p);
        BuildButtonList(p);
    }

    private void BuildPreview(PanelProfile p)
    {
        var tabs = PanelDraft.Tabs(p);
        if (tabs.Count > 0 && !tabs.Contains(_previewTab)) _previewTab = Button(_buttonId ?? "")?.Group is { Length: > 0 } g ? g : tabs[0];
        var head = new StackPanel { Margin = new Thickness(4, 0, 4, 6), Spacing = 4 };
        head.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { Monogram(p.Name, 22), new TextBlock { Text = p.Name, Foreground = TileText, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center } },
        });
        head.Children.Add(new TextBlock { Text = "As on the panel: click a button to edit it, drag to move it", FontSize = 11, Foreground = Faint });
        var content = new StackPanel { Spacing = 8, Children = { head } };
        if (p.HeaderNote is { Length: > 0 } note) content.Children.Add(new TextBlock { Text = note, FontSize = 12, Foreground = new SolidColorBrush(Color.Parse("#FFB74D")), Margin = new Thickness(4, -6, 4, 0) });
        if (p.Hint is { Length: > 0 } h) content.Children.Add(new TextBlock { Text = h, FontSize = 11, Foreground = Faint, Margin = new Thickness(4, -6, 4, 0) });
        if (tabs.Count > 0)
        {
            var strip = new WrapPanel();
            foreach (var t in tabs)
            {
                var name = t;
                var on = t == _previewTab;
                var tab = new Border
                {
                    Padding = new Thickness(12, 4), CornerRadius = new CornerRadius(12), Margin = new Thickness(0, 0, 6, 6),
                    Background = on ? new SolidColorBrush(AccentColor, 0.3) : TileBg,
                    Child = new TextBlock { Text = t, FontSize = 12, Foreground = TileText },
                };
                tab.PointerPressed += (_, _) => { _previewTab = name; BuildPreview(Profile!); };
                strip.Children.Add(tab);
            }
            content.Children.Add(strip);
        }
        var grid = new UniformGrid { Columns = 4 };
        foreach (var (group, b) in PanelDraft.Buttons(p).Where(x => tabs.Count == 0 || x.Group == _previewTab)) grid.Children.Add(PreviewTile(b));
        content.Children.Add(grid);
        var addButton = new Button
        {
            Content = Ui.IconLabel(Glyphs.Add, "Add button"), HorizontalAlignment = HorizontalAlignment.Center, FontSize = 12,
            Background = TileBg, Foreground = new SolidColorBrush(Color.Parse("#A3AFBF")),
        };
        addButton.Click += (_, _) =>
        {
            var b = _draft.AddButton(_profileId!, tabs.Count > 0 ? _previewTab : "");
            _buttonId = b.Id;
            BuildRight();
        };
        content.Children.Add(addButton);
        _preview.Content = new Border { Background = PanelBg, CornerRadius = new CornerRadius(8), Padding = new Thickness(12), Child = content };
    }

    private Control PreviewTile(PanelButton b)
    {
        var id = b.Id;
        var stroke = b.Style switch { PanelButtonStyle.Danger => Danger, PanelButtonStyle.Positive => Positive, _ => TileText };
        var tile = new Border
        {
            Margin = new Thickness(3), Height = 68, CornerRadius = new CornerRadius(8), Background = TileBg,
            BorderThickness = new Thickness(id == _buttonId ? 2 : b.Style == PanelButtonStyle.Positive ? 1 : 0),
            BorderBrush = id == _buttonId ? new SolidColorBrush(AccentColor) : Positive,
        };
        var stack = new StackPanel { Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(IconView(b.Icon, stroke, 22));
        stack.Children.Add(new TextBlock { Text = b.Label, FontSize = 12, Foreground = TileText, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 120 });
        var layered = new Grid { Children = { stack } };
        if (b.Toggle)
        {
            var dot = new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Background = Positive, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 6, 6, 0) };
            layered.Children.Add(dot);
        }
        if (b.Confirm)
        {
            var two = new TextBlock { Text = "2×", FontSize = 10, Foreground = Faint, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(6, 4, 0, 0) };
            ToolTip.SetTip(two, "Tap twice to confirm");
            layered.Children.Add(two);
        }
        tile.Child = layered;
        tile.Tag = id;
        tile.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(tile).Properties.IsLeftButtonPressed) return;
            _pressButton = id;
            _pressAt = e.GetPosition(this);
            e.Pointer.Capture(tile);
        };
        tile.PointerMoved += (_, e) =>
        {
            if (_pressButton != id) return;
            if (!_dragging && Math.Abs(e.GetPosition(this).X - _pressAt.X) + Math.Abs(e.GetPosition(this).Y - _pressAt.Y) > 8) _dragging = true;
            if (_dragging) tile.Opacity = 0.5;
        };
        tile.PointerReleased += (_, e) =>
        {
            var dragged = _dragging;
            _dragging = false;
            _pressButton = null;
            tile.Opacity = 1;
            if (!dragged) { SelectButton(id); return; }
            // Dropped on another tile: move before it (after it when dropped on its right half).
            if (_preview.GetVisualsAt(e.GetPosition(_preview)).Select(v => v.FindAncestorOfType<Border>(includeSelf: true)).FirstOrDefault(x => x?.Tag is string) is { Tag: string target } over && target != id)
            {
                var right = e.GetPosition(over).X > over.Bounds.Width / 2;
                var list = PanelDraft.Buttons(Profile!).ToList();
                var i = list.FindIndex(x => x.Button.Id == target);
                var before = right ? (i + 1 < list.Count ? list[i + 1].Button.Id : null) : target;
                if (before != id) _draft.MoveButton(_profileId!, id, before);
            }
        };
        return tile;
    }

    /// <summary>A button's icon: the panel's own icon by name, a PNG, or an emoji.</summary>
    private Control IconView(string? icon, IBrush stroke, double size)
    {
        if (string.IsNullOrWhiteSpace(icon)) return new Border { Height = size };
        if (PanelIconSet.Find(icon) is { } g) return PanelIconSet.Draw(g, stroke, size);
        if (PanelIcons.IsFile(icon))
        {
            var path = new PanelIcons(_store.Directory_).Resolve(icon);
            if (!_pngIcons.TryGetValue(path, out var bmp))
            {
                try { bmp = File.Exists(path) ? new Bitmap(path) : null; }
                catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException) { bmp = null; }
                _pngIcons[path] = bmp;
            }
            return bmp is null ? new TextBlock { Text = "?", Foreground = Faint, HorizontalAlignment = HorizontalAlignment.Center } : new Image { Source = bmp, Width = size, Height = size };
        }
        return new TextBlock { Text = icon, FontSize = size * 0.85, Foreground = TileText, HorizontalAlignment = HorizontalAlignment.Center };
    }

    private const string ButtonColumns = "1.1*,*,64,36";

    private void BuildButtonList(PanelProfile p)
    {
        _buttonList.Children.Clear();
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions(ButtonColumns), Margin = new Thickness(12, 4) };
        string[] names = ["Button", "When tapped", "Look"];
        for (var i = 0; i < names.Length; i++)
        {
            var t = new TextBlock { Text = names[i], FontSize = 12, Opacity = 0.6 };
            Grid.SetColumn(t, i);
            head.Children.Add(t);
        }
        _buttonList.Children.Add(head);
        var tabs = PanelDraft.Tabs(p).Count > 0;
        string? lastGroup = null;
        foreach (var (group, b) in PanelDraft.Buttons(p))
        {
            if (tabs && group != lastGroup)
            {
                _buttonList.Children.Add(new TextBlock { Text = group.ToUpperInvariant(), FontSize = 11, FontWeight = FontWeight.SemiBold, Opacity = 0.6, Margin = new Thickness(12, 8, 12, 2) });
                lastGroup = group;
            }
            var id = b.Id;
            var action = ButtonAction.From(b.Action);
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(ButtonColumns), MinHeight = 40 };
            var label = new Grid { ColumnDefinitions = new ColumnDefinitions("24,*"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            var ic = IconView(b.Icon, Foreground ?? Brushes.Gray, 16);
            ic.Width = 16;
            ic.VerticalAlignment = VerticalAlignment.Center;
            ic.HorizontalAlignment = HorizontalAlignment.Left;
            label.Children.Add(ic);
            var labelText = new TextBlock { Text = b.Label, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            Grid.SetColumn(labelText, 1);
            label.Children.Add(labelText);
            var desc = new TextBlock { Text = action.Describe(LauncherName), FontSize = 12, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 8, 0) };
            var look = new TextBlock { Text = b.Style switch { PanelButtonStyle.Danger => "Red", PanelButtonStyle.Positive => "Green", _ => "Normal" }, FontSize = 12, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center };
            var menu = Ui.IconButton("More actions", Glyphs.More, () => { });
            menu.Flyout = ButtonMenu(id);
            Control[] cells = [label, desc, look, menu];
            for (var i = 0; i < cells.Length; i++) { Grid.SetColumn(cells[i], i); grid.Children.Add(cells[i]); }
            var row = new Border { Child = grid, Padding = new Thickness(8, 0), Margin = new Thickness(4, 0), CornerRadius = new CornerRadius(4), Background = Brushes.Transparent };
            if (id == _buttonId) row.Background = new SolidColorBrush(AccentColor, 0.18);
            row.PointerPressed += (_, e) =>
            {
                if (e.GetCurrentPoint(row).Properties.IsLeftButtonPressed && !(e.Source is Visual v && v.FindAncestorOfType<Button>(includeSelf: true) == menu)) SelectButton(id);
            };
            _buttonList.Children.Add(row);
        }
    }

    private string? LauncherName(string id) => _launchers?.Find(id)?.Name;

    internal void SelectButton(string id)
    {
        if (_buttonId == id) return;
        _buttonId = id;
        if (Button(id) is { Group: { Length: > 0 } g }) _previewTab = g;
        BuildRight();
    }

    private Control ButtonEditor(PanelProfile p)
    {
        if (_buttonId is null || Button(_buttonId) is not { } found)
            return new StackPanel { Spacing = 8, Children = { Ui.Caption("Choose a button on the preview, or add one.") } };
        var (group, b) = found;
        var profileId = p.Id;
        var buttonId = b.Id;
        PanelButton Current() => Button(buttonId)?.Button ?? b;
        ButtonAction Action() => ButtonAction.From(Current().Action);
        var problem = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Ui.ToneColor(StatusTone.Bad)) };
        void Edit(Func<string, PanelButton, (string, PanelButton)> change, string? field = null)
        {
            _typing = field is not null;
            _draft.UpdateButton(profileId, buttonId, change, field);
            _typing = false;
        }
        void EditAction(Func<ButtonAction, ButtonAction> change, string? field = null, bool rebuild = false)
        {
            Edit((g, x) => (g, x with { Action = change(ButtonAction.From(x.Action)).ToJson() }), rebuild ? null : field);
            if (!rebuild) UpdateProblem();
        }

        var title = new TextBlock { Text = b.Label, FontSize = 16, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var dup = Ui.IconButton("Duplicate", Glyphs.Copy, () => { _buttonId = _draft.DuplicateButton(profileId, buttonId).Id; BuildRight(); });
        var del = Ui.IconButton("Remove", Glyphs.Delete, () =>
        {
            var list = PanelDraft.Buttons(Profile!).ToList();
            var i = list.FindIndex(x => x.Button.Id == buttonId);
            _draft.RemoveButton(profileId, buttonId);
            var rest = PanelDraft.Buttons(Profile!);
            _buttonId = rest.Count == 0 ? null : rest[Math.Min(i, rest.Count - 1)].Button.Id;
            BuildRight();
        });
        del.Foreground = new SolidColorBrush(Ui.ToneColor(StatusTone.Bad));
        var titleRow = new DockPanel();
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Children = { dup, del } };
        DockPanel.SetDock(tools, Avalonia.Controls.Dock.Right);
        titleRow.Children.Add(tools);
        titleRow.Children.Add(title);

        var label = new TextBox { Text = b.Label };
        label.TextChanged += (_, _) => { Edit((g, x) => (g, x with { Label = label.Text ?? "" }), "label"); title.Text = label.Text; };
        var iconButton = new Button { HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left };
        void ShowIcon()
        {
            var icon = Current().Icon;
            var view = IconView(icon, Foreground ?? Brushes.Gray, 16);
            view.Width = 16;
            iconButton.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { view, new TextBlock { Text = icon is null ? "None" : PanelIcons.IsFile(icon) ? Path.GetFileName(icon) : icon, TextTrimming = TextTrimming.CharacterEllipsis } } };
        }
        ShowIcon();
        iconButton.Click += async (_, _) =>
        {
            var picked = await new IconPickerDialog(Current().Icon, Current().Label, _store.Directory_, this).ShowDialog<IconChoice?>(Owner);
            if (picked is null) return;
            Edit((g, x) => (g, x with { Icon = picked.Icon }));
            ShowIcon();
        };
        var tab = new TextBox { Text = group, PlaceholderText = "None: one page" };
        tab.LostFocus += (_, _) =>
        {
            var t = (tab.Text ?? "").Trim();
            if (t != (Button(buttonId)?.Group ?? "")) { Edit((_, x) => (t, x)); if (t.Length > 0) _previewTab = t; BuildRight(); }
        };
        var tabs = PanelDraft.Tabs(p);

        var look = Segmented([("0", "Normal"), ("2", "Red"), ("1", "Green")], ((int)b.Style).ToString(), v => Edit((g, x) => (g, x with { Style = (PanelButtonStyle)int.Parse(v) })));

        var action = ButtonAction.From(b.Action);
        var kinds = Enum.GetValues<ActionKind>().ToList();
        var kind = new ComboBox
        {
            ItemsSource = kinds.Select(ButtonAction.KindWords).ToList(), SelectedIndex = kinds.IndexOf(action.Kind),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        kind.SelectionChanged += (_, _) =>
        {
            if (kind.SelectedIndex < 0 || kinds[kind.SelectedIndex] == Action().Kind) return;
            EditAction(a => a.WithKind(kinds[kind.SelectedIndex]), rebuild: true);
            BuildRight();
        };

        void UpdateProblem() => problem.Text = Action().Problem() is { } pr ? Friendly(pr) : "";
        UpdateProblem();

        var stack = new StackPanel { Spacing = 12 };
        stack.Children.Add(titleRow);
        var pair = new Grid { ColumnDefinitions = new ColumnDefinitions("*,10,*") };
        pair.Children.Add(Field("Label", label));
        var iconField = Field("Icon", iconButton);
        Grid.SetColumn(iconField, 2);
        pair.Children.Add(iconField);
        stack.Children.Add(pair);
        stack.Children.Add(Field(tabs.Count > 0 ? $"Tab ({string.Join(", ", tabs)})" : "Tab (optional: buttons with a tab get their own page)", tab));
        stack.Children.Add(Field("Look", look));
        stack.Children.Add(Field("When tapped", kind));
        stack.Children.Add(ActionEditor(action, p, EditAction));
        if (action.SendsInput)
        {
            var focus = Segmented([("no", "Whatever's in front"), ("yes", $"Bring {AppName(p)} forward")], action.Focus ? "yes" : "no", v => { EditAction(a => a with { Focus = v == "yes" }, rebuild: true); BuildRight(); });
            var restore = new CheckBox { Content = "Then give focus back to where I was", IsChecked = action.RestoreFocus, IsEnabled = action.Focus };
            restore.IsCheckedChanged += (_, _) => EditAction(a => a with { RestoreFocus = restore.IsChecked == true });
            var help = Ui.Caption(p.Match.Mode == MatchMode.Foreground && !action.Focus ? $"The panel only shows while {AppName(p)} is in front, so the keys go to it." : "Meeting apps often sit in the background: bring them forward so the keys reach them.");
            stack.Children.Add(Field("Before pressing", new StackPanel { Spacing = 6, Children = { focus, restore, help } }));
        }
        var toggle = new CheckBox { Content = "Shows on/off (a dot when on)", IsChecked = b.Toggle };
        toggle.IsCheckedChanged += (_, _) => Edit((g, x) => (g, x with { Toggle = toggle.IsChecked == true }));
        var confirm = new CheckBox { Content = "Tap twice to confirm", IsChecked = b.Confirm };
        confirm.IsCheckedChanged += (_, _) => Edit((g, x) => (g, x with { Confirm = confirm.IsChecked == true }));
        stack.Children.Add(Field("On the panel", new StackPanel { Children = { toggle, confirm } }));
        stack.Children.Add(TimingExpander(action, EditAction));
        stack.Children.Add(problem);

        var result = Ui.Caption("");
        result.VerticalAlignment = VerticalAlignment.Center;
        var test = Ui.Button("Test in 3 s", async () => await TestAsync(profileId, buttonId, result));
        test.Content = Ui.IconLabel(Glyphs.Play, "Test in 3 s");
        test.Margin = new Thickness(0);
        stack.Children.Add(new StackPanel { Spacing = 6, Children = { test, result } });
        stack.Children.Add(Ui.Caption($"Id {buttonId}: what the panel sends"));
        return stack;
    }

    private static string AppName(PanelProfile p) => p.Match.Process.Length > 0 ? Path.GetFileNameWithoutExtension(p.Match.Process) : "the app";

    /// <summary>The control that fits each action type (agent design 04 § B).</summary>
    private Control ActionEditor(ButtonAction a, PanelProfile p, Action<Func<ButtonAction, ButtonAction>, string?, bool> edit)
    {
        switch (a.Kind)
        {
            case ActionKind.Keys:
            {
                var box = new TextBox { Text = a.Value, PlaceholderText = "Alt+A, or a sequence: Ctrl+K, S" };
                box.TextChanged += (_, _) => edit(x => x with { Value = box.Text ?? "" }, "keys", false);
                var record = Ui.Button("Record", async () =>
                {
                    var keys = await new KeyRecorderDialog(_host, sequence: a.Value.Contains(',')).ShowDialog<string?>(Owner);
                    if (keys is not null) box.Text = keys;
                });
                record.Content = Ui.IconLabel(Glyphs.Record, "Record");
                record.Margin = new Thickness(8, 0, 0, 0);
                var row = new DockPanel { Children = { record, box } };
                DockPanel.SetDock(record, Avalonia.Controls.Dock.Right);
                return Field("Keys", new StackPanel { Spacing = 4, Children = { row, Ui.Caption("Win combos and sequences work: Ctrl+K, S presses Ctrl+K, then S.") } });
            }
            case ActionKind.Chat:
            {
                var box = new TextBox { Text = a.Value, PlaceholderText = "showmethemoney" };
                box.TextChanged += (_, _) => edit(x => x with { Value = box.Text ?? "" }, "chat", false);
                return Field("Message", new StackPanel { Spacing = 4, Children = { box, Ui.Caption("Opens chat with Enter, types it, sends with Enter. For cheat codes.") } });
            }
            case ActionKind.Text:
            {
                var box = new TextBox { Text = a.Value, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 64 };
                box.TextChanged += (_, _) => edit(x => x with { Value = box.Text ?? "" }, "text", false);
                return Field("Text to type", box);
            }
            case ActionKind.Launch:
            {
                var list = _launchers?.Launchers ?? [];
                var combo = new ComboBox { ItemsSource = list.Select(l => l.Name).ToList(), SelectedIndex = list.ToList().FindIndex(l => l.Id == a.Value), HorizontalAlignment = HorizontalAlignment.Stretch, PlaceholderText = list.Count == 0 ? "No launchers yet" : "Choose a launcher" };
                combo.SelectionChanged += (_, _) => { if (combo.SelectedIndex >= 0) edit(x => x with { Value = list[combo.SelectedIndex].Id }, null, false); };
                return Field("Launcher", new StackPanel { Spacing = 4, Children = { combo, Ui.Caption("From the Launchers page.") } });
            }
            case ActionKind.Url:
            {
                var box = new TextBox { Text = a.Value, PlaceholderText = "https://…" };
                var check = Ui.Caption("");
                void Check() => check.Text = LauncherDraft.LinkProblem(box.Text ?? "") ?? "";
                box.TextChanged += (_, _) => { edit(x => x with { Value = (box.Text ?? "").Trim() }, "url", false); Check(); };
                Check();
                return Field("Address", new StackPanel { Spacing = 4, Children = { box, check } });
            }
            case ActionKind.Volume:
            {
                var mode = a.Value.StartsWith('+') ? "up" : a.Value.StartsWith('-') ? "down" : "set";
                var amount = int.TryParse(a.Value.TrimStart('+', '-'), out var n) ? n : 5;
                var slider = new Slider { Minimum = mode == "set" ? 0 : 1, Maximum = mode == "set" ? 100 : 50, Value = amount, Width = 200 };
                var shown = new TextBlock { Text = amount.ToString(), Width = 30, VerticalAlignment = VerticalAlignment.Center };
                string Value(string m, int v) => m switch { "up" => $"+{v}", "down" => $"-{v}", _ => v.ToString() };
                var seg = Segmented([("set", "Set to"), ("up", "Up by"), ("down", "Down by")], mode, m => { edit(x => x with { Value = Value(m, m == "set" ? 30 : 5) }, null, true); BuildRight(); });
                slider.PropertyChanged += (_, e) =>
                {
                    if (e.Property != RangeBase.ValueProperty) return;
                    shown.Text = ((int)slider.Value).ToString();
                    edit(x => x with { Value = Value(mode, (int)slider.Value) }, "volume", false);
                };
                return Field("Volume", new StackPanel { Spacing = 8, Children = { seg, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { slider, shown } } } });
            }
            case ActionKind.Mute:
                return Field("Mute", Segmented([("toggle", "Toggle"), ("on", "Mute"), ("off", "Unmute")], a.Value.ToLowerInvariant(), v => edit(x => x with { Value = v }, null, false)));
            case ActionKind.Multi:
                return Field("Steps", StepsEditor(a, edit));
            default:
                return new Border();
        }
    }

    /// <summary>Several steps (up to 16), each a type and value with an optional wait before it.</summary>
    private Control StepsEditor(ButtonAction a, Action<Func<ButtonAction, ButtonAction>, string?, bool> edit)
    {
        var list = new StackPanel { Spacing = 6 };
        var kinds = Enum.GetValues<ActionKind>().Where(k => k != ActionKind.Multi).ToList();
        for (var i = 0; i < a.Steps.Count; i++)
        {
            var index = i;
            var s = a.Steps[i];
            ButtonAction WithStep(ButtonAction x, Func<ButtonAction, ButtonAction> f) => x with { Steps = x.Steps.Select((st, k) => k == index ? f(st) : st).ToList() };
            var kind = new ComboBox { ItemsSource = kinds.Select(k => k.ToString()).ToList(), SelectedIndex = kinds.IndexOf(s.Kind), Width = 90, FontSize = 12 };
            kind.SelectionChanged += (_, _) => { if (kind.SelectedIndex >= 0) { edit(x => WithStep(x, st => st.WithKind(kinds[kind.SelectedIndex])), null, true); BuildRight(); } };
            var value = new TextBox { Text = s.Value, FontSize = 12, PlaceholderText = s.Kind switch { ActionKind.Keys => "Alt+A", ActionKind.Volume => "40, +5, -5", ActionKind.Mute => "toggle", ActionKind.Launch => "launcher id", _ => "" } };
            value.TextChanged += (_, _) => edit(x => WithStep(x, st => st with { Value = value.Text ?? "" }), $"step{index}", false);
            var wait = new NumericUpDown { Value = s.DelayMs, Minimum = 0, Maximum = 2000, Increment = 50, Width = 96, FontSize = 12, PlaceholderText = "wait ms", FormatString = "0" };
            ToolTip.SetTip(wait, "Wait this long before the step (ms)");
            wait.ValueChanged += (_, e) => edit(x => WithStep(x, st => st with { DelayMs = e.NewValue is { } d && d > 0 ? (int)d : null }), $"wait{index}", false);
            var remove = Ui.IconButton("Remove the step", Glyphs.Cancel, () => { if (a.Steps.Count > 1) { edit(x => x with { Steps = x.Steps.Where((_, k) => k != index).ToList() }, null, true); BuildRight(); } });
            var row = new DockPanel();
            var number = new TextBlock { Text = $"{i + 1}", Width = 18, Opacity = 0.6, VerticalAlignment = VerticalAlignment.Center };
            foreach (var (c, d) in new (Control, Dock)[] { (number, Avalonia.Controls.Dock.Left), (kind, Avalonia.Controls.Dock.Left), (remove, Avalonia.Controls.Dock.Right), (wait, Avalonia.Controls.Dock.Right) })
            {
                DockPanel.SetDock(c, d);
                c.Margin = new Thickness(0, 0, 6, 0);
                row.Children.Add(c);
            }
            row.Children.Add(value);
            list.Children.Add(row);
        }
        var add = Ui.Button("Add a step", () => { edit(x => x with { Steps = [.. x.Steps, new ButtonAction()] }, null, true); BuildRight(); });
        add.Content = Ui.IconLabel(Glyphs.Add, "Add a step");
        add.IsEnabled = a.Steps.Count < AgentAction.MaxMultiSteps;
        list.Children.Add(add);
        list.Children.Add(Ui.Caption($"Up to {AgentAction.MaxMultiSteps} steps, in order. A step's wait comes before it."));
        return list;
    }

    private static Control TimingExpander(ButtonAction a, Action<Func<ButtonAction, ButtonAction>, string?, bool> edit)
    {
        NumericUpDown Number(int? value, int max, Action<int?> set)
        {
            var n = new NumericUpDown { Value = value, Minimum = 0, Maximum = max, Increment = 10, Width = 120, PlaceholderText = "default", FormatString = "0" };
            n.ValueChanged += (_, e) => set(e.NewValue is { } v ? (int)v : null);
            return n;
        }
        Control Line(string label, NumericUpDown box) => new DockPanel
        {
            Margin = new Thickness(0, 2),
            Children = { WithDock(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { box, new TextBlock { Text = "ms", VerticalAlignment = VerticalAlignment.Center } } }, Avalonia.Controls.Dock.Right), new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap } },
        };
        var lines = new StackPanel { Spacing = 4 };
        lines.Children.Add(Line("Wait before", Number(a.DelayMs, 2000, v => edit(x => x with { DelayMs = v }, "delay", false))));
        if (a.Kind is ActionKind.Text or ActionKind.Chat) lines.Children.Add(Line("Between characters", Number(a.CharDelayMs, 500, v => edit(x => x with { CharDelayMs = v }, "chardelay", false))));
        if (a.Focus) lines.Children.Add(Line("Wait after focusing", Number(a.FocusSettleMs, 2000, v => edit(x => x with { FocusSettleMs = v }, "settle", false))));
        return new Expander { Header = "Timing", HorizontalAlignment = HorizontalAlignment.Stretch, Content = lines };
    }

    private static Control WithDock(Control c, Dock d) { DockPanel.SetDock(c, d); return c; }

    private async Task TestAsync(string profileId, string buttonId, TextBlock result)
    {
        result.Opacity = 1;
        result.ClearValue(TextBlock.ForegroundProperty);
        for (var s = 3; s > 0; s--)
        {
            result.Text = $"In {s}… switch to the app if it has to be in front";
            await Task.Delay(1000);
        }
        if (_draft.Find(profileId) is not { } p) return;
        var r = await _service.TestAsync(p, buttonId);
        result.Foreground = new SolidColorBrush(Ui.ToneColor(r.Ok ? StatusTone.Ok : StatusTone.Bad));
        result.Text = r.Ok ? "Done, as the panel would." : Friendly(r.Message ?? r.Outcome.ToString());
    }

    // ---- When it shows tab

    private Control WhenTab(PanelProfile p)
    {
        var id = p.Id;
        void Edit(Func<PanelProfile, PanelProfile> change, string? field = null)
        {
            _typing = field is not null;
            _draft.Update(id, change, field);
            _typing = false;
            UpdateMatch();
        }
        var process = new TextBox { Text = p.Match.Process, PlaceholderText = "Zoom.exe", Width = 220 };
        process.TextChanged += (_, _) => Edit(x => x with { Match = x.Match with { Process = (process.Text ?? "").Trim() } }, "process");
        var pick = Ui.Button("Pick a running app…", async () =>
        {
            if (await new RunningAppDialog().ShowDialog<WindowInfo?>(Owner) is { } w) { process.Text = w.Process; }
        });
        var mode = Segmented([("Foreground", "While it's in front"), ("WindowExists", "While it's open")], p.Match.Mode.ToString(),
            v => Edit(x => x with { Match = x.Match with { Mode = Enum.Parse<MatchMode>(v) } }));
        var mic = new ToggleSwitch { IsChecked = p.Match.MicInUse, OnContent = "On", OffContent = "Off" };
        mic.IsCheckedChanged += (_, _) => Edit(x => x with { Match = x.Match with { MicInUse = mic.IsChecked == true } });

        var title = new TextBox { Text = p.Match.WindowTitle ?? "", PlaceholderText = "Any title", Width = 240 };
        var titleProblem = Ui.Caption("Leave empty for any. Regular expressions allowed: ^Zoom Meeting");
        title.TextChanged += (_, _) =>
        {
            var t = title.Text ?? "";
            try { _ = new Regex(t); titleProblem.Text = "Leave empty for any. Regular expressions allowed: ^Zoom Meeting"; titleProblem.ClearValue(TextBlock.ForegroundProperty); }
            catch (ArgumentException) { titleProblem.Text = "That isn't a valid pattern yet."; titleProblem.Foreground = new SolidColorBrush(Ui.ToneColor(StatusTone.Bad)); }
            Edit(x => x with { Match = x.Match with { WindowTitle = string.IsNullOrWhiteSpace(t) ? null : t } }, "title");
        };
        var priority = new NumericUpDown { Value = p.Priority, Minimum = 0, Maximum = 1000, Increment = 10, Width = 140, FormatString = "0" };
        priority.ValueChanged += (_, e) => { if (e.NewValue is { } v) Edit(x => x with { Priority = (int)v }, "priority"); };
        var game = new ToggleSwitch { IsChecked = p.Game, OnContent = "On", OffContent = "Off" };
        game.IsCheckedChanged += (_, _) => Edit(x => x with { Game = game.IsChecked == true });

        var more = new Expander
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsExpanded = p.Match.WindowTitle is not null || p.Game || p.Priority != 50,
            Header = Head(Glyphs.Sliders, "More conditions", "Window title, priority, games"),
            Content = new StackPanel
            {
                Spacing = 4,
                Children =
                {
                    Plain("Window title contains", titleProblem, title),
                    Plain("Priority", Ui.Caption("When several profiles match, the higher one shows"), priority),
                    Plain("This is a game", Ui.Caption("Sends keys as scan codes, which games read"), game),
                },
            },
        };
        _matchBar = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(12, 8), Margin = new Thickness(0, 12, 0, 0), BorderThickness = new Thickness(1) };
        return new StackPanel
        {
            Spacing = 4,
            Children =
            {
                SetRow(Glyphs.Apps, "App", Ui.Caption("The program that has to be running"), process, pick),
                SetRow(Glyphs.Layers, "Show the panel", Ui.Caption("\"While it's open\" suits meeting apps, which you often leave in the background"), mode),
                SetRow(Glyphs.Mic, "Only during a call", Ui.Caption("While the app is using the microphone (muted counts)"), mic),
                more,
                _matchBar,
            },
        };
    }

    private void UpdateMatch()
    {
        if (_matchBar is null || Profile is not { } p) return;
        var (ok, why) = p.Match.Process.Length == 0 ? (false, "choose the app first") : _service.Check(p);
        var tone = ok ? StatusTone.Ok : StatusTone.Neutral;
        var color = Ui.ToneColor(tone);
        _matchBar.Background = new SolidColorBrush(color, 0.12);
        _matchBar.BorderBrush = new SolidColorBrush(color, 0.4);
        _matchBar.Child = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 10,
            Children =
            {
                Ui.GlyphText(ok ? Glyphs.Check : Glyphs.Info, 16),
                new TextBlock
                {
                    TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
                    Text = ok ? $"Matches now: \"{why}\". {(_draft.Dirty ? "Save, and" : "")} this panel is on the panel{(_draft.Dirty ? "" : " (unless a higher priority one matches too)")}."
                              : $"Doesn't match now: {why}.",
                },
            },
        };
    }

    // ---- Panel details tab

    private Control DetailsTab(PanelProfile p)
    {
        var id = p.Id;
        void Edit(Func<PanelProfile, PanelProfile> change, string? field = null)
        {
            _typing = field is not null;
            _draft.Update(id, change, field);
            _typing = false;
        }
        var name = new TextBox { Text = p.Name, Width = 260 };
        name.TextChanged += (_, _) => Edit(x => x with { Name = name.Text ?? "" }, "name");
        name.LostFocus += (_, _) => BuildRight();
        var note = new TextBox { Text = p.HeaderNote ?? "", PlaceholderText = "e.g. Cheats disable achievements", Width = 260 };
        note.TextChanged += (_, _) => Edit(x => x with { HeaderNote = string.IsNullOrWhiteSpace(note.Text) ? null : note.Text }, "note");
        var hint = new TextBox { Text = p.Hint ?? "", PlaceholderText = "e.g. Camera briefly focuses Teams", Width = 260 };
        hint.TextChanged += (_, _) => Edit(x => x with { Hint = string.IsNullOrWhiteSpace(hint.Text) ? null : hint.Text }, "hint");
        var notify = new ToggleSwitch { IsChecked = p.NotifyWhenNotSelected, OnContent = "On", OffContent = "Off" };
        notify.IsCheckedChanged += (_, _) => Edit(x => x with { NotifyWhenNotSelected = notify.IsChecked == true });
        var dup = Ui.Button("Duplicate", () => { _profileId = _draft.Duplicate(id).Id; BuildProfiles(); BuildRight(); });
        var remove = Ui.Button("Remove this panel", () => RemoveProfile(id));
        remove.Foreground = new SolidColorBrush(Ui.ToneColor(StatusTone.Bad));
        return new StackPanel
        {
            Spacing = 4,
            Children =
            {
                SetRow(Glyphs.Rename, "Name", Ui.Caption("Shown in the panel's header"), name),
                SetRow(Glyphs.Info, "Header note", Ui.Caption("One line under the name, in amber"), note),
                SetRow(Glyphs.Info, "Hint", Ui.Caption("A quieter line under it"), hint),
                SetRow(Glyphs.Layers, "Tabs", Ui.Caption(PanelDraft.Tabs(p) is { Count: > 0 } t ? $"{string.Join(", ", t)}: give a button a tab on the Buttons tab" : "One page. Give a button a tab (Buttons tab) to split the panel into tabs"), ClearTabsButton(p)),
                SetRow(Glyphs.Bell, "Tell me on the other PC", Ui.Caption("While this panel is active and the other PC has the keyboard, its KVM button shows a badge (an incoming call)"), notify),
                SetRow(Glyphs.Copy, "Duplicate or remove", Ui.Caption($"Id {id}"), dup, remove),
            },
        };
    }

    private Control ClearTabsButton(PanelProfile p)
    {
        var b = Ui.Button("Put all on one page", () => { _draft.ClearTabs(p.Id); _previewTab = ""; BuildRight(); });
        b.IsVisible = PanelDraft.Tabs(p).Count > 0;
        return b;
    }

    private void RemoveProfile(string id)
    {
        var i = _draft.IndexOf(id);
        _draft.Remove(id);
        _profileId = _draft.Items.Count == 0 ? null : _draft.Items[Math.Min(i, _draft.Items.Count - 1)].Id;
        _buttonId = FirstButton();
        BuildProfiles();
        BuildRight();
    }

    // ---- menus and adding

    private MenuFlyout AddMenu()
    {
        var menu = new MenuFlyout();
        menu.Items.Add(Item(Glyphs.Apps, "From a running app…", () => _ = AddFromRunningAppAsync()));
        menu.Items.Add(Item(Glyphs.Add, "Blank panel", () => Added(_draft.Add(new PanelProfile { Name = "New panel", Match = new PanelMatch { Process = "" } }))));
        menu.Items.Add(new Separator());
        foreach (var t in PanelTemplates.All)
        {
            var template = t;
            menu.Items.Add(Item(Glyphs.Layers, $"Template: {t.Name}", () => Added(_draft.Add(template))));
        }
        return menu;
    }

    private MenuFlyout ProfileMenu(PanelProfile p)
    {
        var id = p.Id;
        var menu = new MenuFlyout();
        menu.Items.Add(Item(Glyphs.Copy, "Duplicate", () => Added(_draft.Duplicate(id))));
        menu.Items.Add(Item(Glyphs.Delete, "Remove", () => RemoveProfile(id)));
        return menu;
    }

    private MenuFlyout ButtonMenu(string buttonId)
    {
        var menu = new MenuFlyout();
        menu.Items.Add(Item(Glyphs.Up, "Move earlier", () => _draft.MoveButtonBy(_profileId!, buttonId, -1)));
        menu.Items.Add(Item(Glyphs.Down, "Move later", () => _draft.MoveButtonBy(_profileId!, buttonId, 1)));
        menu.Items.Add(Item(Glyphs.Copy, "Duplicate", () => { _buttonId = _draft.DuplicateButton(_profileId!, buttonId).Id; BuildRight(); }));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(Glyphs.Delete, "Remove", () => { _draft.RemoveButton(_profileId!, buttonId); if (_buttonId == buttonId) { _buttonId = FirstButton(); BuildRight(); } }));
        return menu;
    }

    private static MenuItem Item(string glyph, string text, Action click)
    {
        var item = new MenuItem { Header = text, Icon = new TextBlock { Text = glyph, FontFamily = Ui.Glyph.Font, FontSize = 16 } };
        item.Click += (_, _) => click();
        return item;
    }

    private void Added(PanelProfile p)
    {
        _profileId = p.Id;
        _buttonId = FirstButton();
        _previewTab = "";
        _tab = p.Match.Process.Length == 0 ? "when" : "buttons";
        BuildProfiles();
        BuildRight();
    }

    private async Task AddFromRunningAppAsync()
    {
        if (await new RunningAppDialog().ShowDialog<WindowInfo?>(Owner) is not { } w) return;
        var template = PanelTemplates.All.FirstOrDefault(t => string.Equals(t.Match.Process, w.Process, StringComparison.OrdinalIgnoreCase));
        Added(_draft.Add(template ?? new PanelProfile
        {
            Name = Path.GetFileNameWithoutExtension(w.Process),
            Match = new PanelMatch { Process = w.Process, Mode = MatchMode.Foreground },
        }));
    }

    private Window Owner => (Window)TopLevel.GetTopLevel(this)!;

    // ---- small builders

    private static Control Field(string label, Control input) => new StackPanel { Spacing = 4, Children = { new TextBlock { Text = label, FontSize = 12, Opacity = 0.8 }, input } };

    private static Control Head(string glyph, string title, string caption) => new StackPanel
    {
        Orientation = Orientation.Horizontal, Spacing = 16,
        Children = { Ui.GlyphText(glyph, 20), new StackPanel { Children = { new TextBlock { Text = title }, Ui.Caption(caption) } } },
    };

    private static Control SetRow(string glyph, string title, Control caption, params Control[] right)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), MinHeight = 48 };
        var icon = Ui.GlyphText(glyph, 20);
        icon.Margin = new Thickness(0, 0, 16, 0);
        grid.Children.Add(icon);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { new TextBlock { Text = title }, caption } };
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
        foreach (var c in right) { if (c is Button b) b.Margin = new Thickness(0); controls.Children.Add(c); }
        Grid.SetColumn(controls, 2);
        grid.Children.Add(controls);
        return Ui.Card(grid);
    }

    private static Control Plain(string title, Control caption, Control right)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), MinHeight = 44, Margin = new Thickness(36, 0, 0, 0) };
        grid.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { new TextBlock { Text = title }, caption } });
        right.VerticalAlignment = VerticalAlignment.Center;
        right.Margin = new Thickness(16, 0, 0, 0);
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);
        return grid;
    }

    /// <summary>A Fluent segmented control: one choice of a few, by key.</summary>
    internal static Control Segmented((string Key, string Text)[] options, string selected, Action<string> picked)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var buttons = new List<ToggleButton>();
        for (var i = 0; i < options.Length; i++)
        {
            var (key, text) = options[i];
            var b = new ToggleButton
            {
                Content = text, IsChecked = string.Equals(key, selected, StringComparison.OrdinalIgnoreCase), FontSize = 12, Padding = new Thickness(10, 5),
                CornerRadius = options.Length == 1 ? new CornerRadius(4) : i == 0 ? new CornerRadius(4, 0, 0, 4) : i == options.Length - 1 ? new CornerRadius(0, 4, 4, 0) : new CornerRadius(0),
            };
            b.Click += (_, _) =>
            {
                foreach (var o in buttons) o.IsChecked = o == b;
                picked(key);
            };
            buttons.Add(b);
            row.Children.Add(b);
        }
        return row;
    }
}

/// <summary>The icon picker's answer: a panel icon name, an emoji, a PNG path, or null for none.</summary>
internal sealed record IconChoice(string? Icon);

/// <summary>Choose an icon (agent design 08 § B): the panel's icons with search, emoji, or a PNG; a preview in the panel's look.</summary>
internal sealed class IconPickerDialog : AgentDialog
{
    private static readonly string[] Emoji = ["🎤", "🔇", "📷", "🖥️", "💬", "✋", "📞", "⏺️", "⏸️", "▶️", "⏹️", "🔊", "🔉", "⭐", "❤️", "🔥", "⚡", "💎", "💰", "🏆", "🚩", "🎮", "🎵", "🎬", "🗺️", "🔒", "🔑", "⚙️", "📁", "🌐", "✉️", "📅", "✅", "❌", "⚠️", "👍", "👎", "😀", "🙂", "😂", "🎉", "☕", "🍕", "🐞", "🧪", "🛡️", "⛽", "🏠"];
    private readonly UniformGrid _grid = new() { Columns = 8 };
    private readonly TextBox _search = new() { PlaceholderText = "Search icons" };
    private readonly ContentControl _preview = new();
    private readonly string _label;
    private readonly string _configDir;
    private string? _icon;
    private string _mode = "icons";

    public IconPickerDialog(string? icon, string label, string configDir, Control styleSource) : base("Choose an icon", 600)
    {
        _icon = icon;
        _label = label;
        _configDir = configDir;
        _mode = icon is null || PanelIconSet.Find(icon) is not null ? "icons" : PanelIcons.IsFile(icon) ? "image" : "emoji";
        var tabs = PanelsPage.Segmented([("icons", "Icons"), ("emoji", "Emoji"), ("image", "Image…")], _mode, m => { _mode = m; if (m == "image") _ = PickImageAsync(); else Fill(); });
        var top = new DockPanel();
        DockPanel.SetDock(tabs, Avalonia.Controls.Dock.Right);
        tabs.Margin = new Thickness(8, 0, 0, 0);
        top.Children.Add(tabs);
        top.Children.Add(_search);
        Body.Children.Add(top);
        Body.Children.Add(new ScrollViewer { MaxHeight = 320, Content = _grid });
        Body.Children.Add(_preview);
        _search.TextChanged += (_, _) => Fill();
        AddButton("No icon", () => Close(new IconChoice(null)));
        AddButton("Cancel", () => Close(null));
        AddButton("Use icon", () => Close(new IconChoice(_icon)), accent: true);
        Fill();
    }

    private void Fill()
    {
        _grid.Children.Clear();
        var words = (_search.Text ?? "").Trim();
        if (_mode == "emoji")
        {
            foreach (var e in Emoji) _grid.Children.Add(Cell(e, new TextBlock { Text = e, FontSize = 22, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }, e));
            if (words.Length > 0 && !words.All(char.IsAsciiLetterOrDigit))
                _grid.Children.Insert(0, Cell(words, new TextBlock { Text = words, FontSize = 22, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }, words));
        }
        else
        {
            foreach (var (name, g) in PanelIconSet.Icons.Where(kv => words.Length == 0 || kv.Key.Contains(words, StringComparison.OrdinalIgnoreCase)))
                _grid.Children.Add(Cell(name, PanelIconSet.Draw(g, Foreground ?? Brushes.White, 24), name));
        }
        ShowPreview();
    }

    private Control Cell(string icon, Control art, string tip)
    {
        var on = icon == _icon;
        var cell = new Border { Height = 48, Margin = new Thickness(3), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(on ? 2 : 0), Child = art };
        cell.Bind(Border.BackgroundProperty, cell.GetResourceObservable("AgentCard2Brush"));
        if (on) cell.Bind(Border.BorderBrushProperty, cell.GetResourceObservable("AgentAccentBrush"));
        ToolTip.SetTip(cell, tip);
        cell.PointerPressed += (_, _) => { _icon = icon; Fill(); };
        cell.DoubleTapped += (_, _) => Close(new IconChoice(icon));
        return cell;
    }

    private void ShowPreview()
    {
        Control art = _icon is null ? new Border { Height = 22 }
            : PanelIconSet.Find(_icon) is { } g ? PanelIconSet.Draw(g, new SolidColorBrush(Color.Parse("#E6EDF5")), 22)
            : PanelIcons.IsFile(_icon) ? new TextBlock { Text = Path.GetFileName(_icon), FontSize = 11, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center }
            : new TextBlock { Text = _icon, FontSize = 20, HorizontalAlignment = HorizontalAlignment.Center };
        var tile = new Border
        {
            Width = 104, Height = 68, CornerRadius = new CornerRadius(8), Background = new SolidColorBrush(Color.Parse("#1A222D")),
            Child = new StackPanel { Spacing = 5, VerticalAlignment = VerticalAlignment.Center, Children = { art, new TextBlock { Text = _label, FontSize = 12, Foreground = new SolidColorBrush(Color.Parse("#E6EDF5")), HorizontalAlignment = HorizontalAlignment.Center } } },
        };
        _preview.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 12,
            Children = { new Border { Background = new SolidColorBrush(Color.Parse("#0B0F14")), Padding = new Thickness(6), CornerRadius = new CornerRadius(8), Child = tile }, Ui.Caption($"{_icon ?? "No icon"} · how it looks on the panel") },
        };
        if (_preview.Content is StackPanel sp && sp.Children[1] is Control c) c.VerticalAlignment = VerticalAlignment.Center;
    }

    private async Task PickImageAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose a PNG", AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("PNG images") { Patterns = ["*.png"] }],
        });
        if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path) { _mode = "icons"; Fill(); return; }
        // Copied into the agent's folder so the panel keeps it if the original moves.
        var folder = Path.Combine(_configDir, "icons");
        Directory.CreateDirectory(folder);
        var dest = Path.Combine(folder, Path.GetFileName(path));
        if (!string.Equals(Path.GetFullPath(path), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase)) File.Copy(path, dest, overwrite: true);
        _icon = "custom:" + Path.Combine("icons", Path.GetFileName(path));
        ShowPreview();
    }
}

/// <summary>
/// Record keys for a button (agent design 08 § A): one chord or a sequence ("Ctrl+K, S"), Win combos included,
/// through the low-level hook that also keeps the keys from Windows while the dialog is open.
/// </summary>
internal sealed class KeyRecorderDialog : AgentDialog
{
    private readonly KeyboardHook _hook = new();
    private readonly ContentControl _keys = new() { HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _hint = Ui.Caption("");
    private readonly Border _warning = new() { IsVisible = false, CornerRadius = new CornerRadius(6), Padding = new Thickness(12, 8), BorderThickness = new Thickness(1) };
    private readonly Button _use;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private readonly string _ownHotkey;
    private readonly IAgentUiHost _host;
    private KeySequence _sequence;
    private bool _isSequence;

    public KeyRecorderDialog(IAgentUiHost host, bool sequence) : base("Record keys", 500)
    {
        _host = host;
        _isSequence = sequence;
        _sequence = new KeySequence(sequence);
        _ownHotkey = host.Status().Hotkey;
        var zone = new Border { BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(8), Padding = new Thickness(16, 28), Child = new StackPanel { Spacing = 12, Children = { _keys, _hint } } };
        zone.Bind(Border.BorderBrushProperty, zone.GetResourceObservable("AgentAccentBrush"));
        _hint.HorizontalAlignment = HorizontalAlignment.Center;
        var seq = new CheckBox { Content = "Record a sequence", IsChecked = sequence };
        seq.IsCheckedChanged += (_, _) => { _isSequence = seq.IsChecked == true; _sequence = new KeySequence(_isSequence); ShowKeys(); };
        var color = Ui.ToneColor(StatusTone.Warn);
        _warning.Background = new SolidColorBrush(color, 0.12);
        _warning.BorderBrush = new SolidColorBrush(color, 0.4);
        Body.Children.Add(zone);
        Body.Children.Add(new DockPanel { Children = { WithDock(seq, Avalonia.Controls.Dock.Left), new TextBlock { Text = "Esc is recorded too; use the buttons", FontSize = 12, Opacity = 0.7, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center } } });
        Body.Children.Add(_warning);
        AddButton("Clear", () => { _sequence.Clear(); ShowKeys(); });
        AddButton("Cancel", () => Close(null));
        _use = AddButton("Use these keys", () => Close(_sequence.Text), accent: true);
        _hook.Chord += (chord, live) =>
        {
            if (chord is null) { if (_sequence.Chords.Count == 0) _keys.Content = live.Length > 0 ? Ui.KeyChips(live) : Waiting(); return; }
            _sequence.Add(KeySequence.Normalize(chord), DateTimeOffset.Now);
            ShowKeys();
        };
        _timer.Tick += (_, _) => { var was = _sequence.Finished; _sequence.Tick(DateTimeOffset.Now); if (!was && _sequence.Finished) ShowKeys(); };
        Opened += (_, _) => { _host.Settings?.PauseHotkey(true); _hook.Start(); _timer.Start(); };
        Closed += (_, _) => { _hook.Dispose(); _timer.Stop(); _host.Settings?.PauseHotkey(false); };
        ShowKeys();
    }

    private static Control WithDock(Control c, Dock d) { DockPanel.SetDock(c, d); return c; }

    private static Control Waiting() => new TextBlock { Text = "Press the keys…", FontSize = 20, Opacity = 0.7 };

    private void ShowKeys()
    {
        var chords = _sequence.Chords;
        if (chords.Count == 0) _keys.Content = Waiting();
        else
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            for (var i = 0; i < chords.Count; i++)
            {
                if (i > 0) row.Children.Add(new TextBlock { Text = ",", VerticalAlignment = VerticalAlignment.Center, Opacity = 0.6 });
                row.Children.Add(Ui.KeyChips(chords[i]));
            }
            _keys.Content = row;
        }
        _hint.Text = chords.Count == 0 ? "e.g. Win+Alt+K to mute Teams"
            : _isSequence ? (_sequence.Finished ? "Done (a pause ends the sequence). Clear to start again." : "Keep pressing to add steps. A pause of 1.5 s ends the recording.")
            : "Press again to change, or use these keys.";
        var clash = chords.Any(c => string.Equals(c, _ownHotkey, StringComparison.OrdinalIgnoreCase));
        _warning.IsVisible = clash;
        _warning.Child = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Text = $"{_ownHotkey} is this agent's own switch hotkey. Pressing it from the panel would switch the KVM." };
        _use.IsEnabled = chords.Count > 0 && KeyChord.ParseSequence(_sequence.Text) is not null;
    }
}

/// <summary>Pick a running app (for "When it shows" and New › From a running app): its icon, exe and window title.</summary>
internal sealed class RunningAppDialog : AgentDialog
{
    private readonly ListBox _list = new() { Height = 360 };
    private readonly Button _use;

    public RunningAppDialog() : base("Pick a running app", 560)
    {
        Body.Children.Add(_list);
        Body.Children.Add(Ui.Caption("Apps with a window open now. Start the app first if it isn't here."));
        AddButton("Cancel", () => Close(null));
        _use = AddButton("Choose an app", () => Close(Selected), accent: true);
        _use.IsEnabled = false;
        _list.SelectionChanged += (_, _) =>
        {
            _use.IsEnabled = Selected is not null;
            _use.Content = Selected is { } w ? $"Use {Path.GetFileNameWithoutExtension(w.Process)}" : "Choose an app";
        };
        _list.DoubleTapped += (_, _) => { if (Selected is not null) Close(Selected); };
        Opened += (_, _) => Dispatcher.UIThread.Post(Fill, DispatcherPriority.Background);
    }

    private WindowInfo? Selected => (_list.SelectedItem as ListBoxItem)?.Tag as WindowInfo;

    private void Fill()
    {
        var own = Environment.ProcessId;
        var (windows, _) = new Win32WindowSystem().Scan();
        foreach (var w in windows.Where(w => w.ProcessId != own && w.Title.Length > 0).GroupBy(w => w.Process, StringComparer.OrdinalIgnoreCase)
                     .Select(g => g.First()).OrderBy(w => w.Process, StringComparer.OrdinalIgnoreCase))
        {
            var icon = new ContentControl { Width = 24, Height = 24 };
            if (RunningApps.ExePath(w.ProcessId) is { } exe && IconExtractor.Extract(new Launcher { Id = "x", Name = w.Process, Target = exe }) is { } png)
            {
                try { icon.Content = new Image { Source = new Bitmap(new MemoryStream(png)) }; }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { }
            }
            _list.Items.Add(new ListBoxItem
            {
                Tag = w,
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 10,
                    Children = { icon, new StackPanel { Children = { new TextBlock { Text = w.Process, FontWeight = FontWeight.SemiBold }, new TextBlock { Text = w.Title, FontSize = 12, Opacity = 0.7, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 440 } } } },
                },
            });
        }
        if (_list.ItemCount > 0) _list.SelectedIndex = 0;
    }
}

/// <summary>Running processes' exe paths (for icons and for launching a running app).</summary>
internal static class RunningApps
{
    public static string? ExePath(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.MainModule?.FileName;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return null;
        }
    }
}
