using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
// WinForms (still referenced until 8.10) brings a global using System.Windows.Forms; these names mean Avalonia's here.
using Application = Avalonia.Application;
using Button = Avalonia.Controls.Button;
using Control = Avalonia.Controls.Control;
using ListBox = Avalonia.Controls.ListBox;
using UserControl = Avalonia.Controls.UserControl;
using Screen = Avalonia.Platform.Screen;
using Orientation = Avalonia.Layout.Orientation;
using HorizontalAlignment = Avalonia.Layout.HorizontalAlignment;
using Brushes = Avalonia.Media.Brushes;
using Color = Avalonia.Media.Color;
using ToolTip = Avalonia.Controls.ToolTip;
using FontFamily = Avalonia.Media.FontFamily;
using Size = Avalonia.Size;

using DeskDashboard.KvmAgent.Settings;

namespace DeskDashboard.KvmAgent.Ui;

/// <summary>What the UI needs from the running agent (Program wires it). Callable from the UI thread.</summary>
public interface IAgentUiHost
{
    AgentStatus Status();

    /// <summary>Raised (any thread) when anything the UI shows may have changed.</summary>
    event EventHandler? Changed;

    /// <summary>This PC's panel colour ("#4FC3F7"), the window's accent.</summary>
    string Accent { get; }

    Task<string> SwitchAsync();
    Task<string> SendTestReportAsync();
    string ReleaseStuckKeys();
    Task SetVolumeAsync(int volume);
    void OpenLog();
    void OpenConfigFolder();

    /// <summary>The existing editor (WinForms) on a page: "launchers", "panels", "integrations". Until those pages are ported.</summary>
    void OpenEditor(string page);

    /// <summary>The Settings page's view of the agent (Phase 8.3); null until the agent has started.</summary>
    IAgentSettings? Settings { get; }

    /// <summary>This PC's launchers and the launcher that runs them (the Launchers page); null until the agent has started.</summary>
    DeskDashboard.KvmAgent.Launchers.LauncherStore? Launchers { get; }
    DeskDashboard.KvmAgent.Launchers.ShellLauncher? Shell { get; }

    /// <summary>This PC's context-panel profiles and the service that matches and runs them (the Panels page).</summary>
    DeskDashboard.KvmAgent.Panels.PanelStore? Panels { get; }
    DeskDashboard.KvmAgent.Panels.PanelService? PanelService { get; }

    /// <summary>Slack and Claude Code on this PC (the Integrations page).</summary>
    DeskDashboard.KvmAgent.Integrations.IntegrationSettingsStore? Integrations { get; }
    DeskDashboard.KvmAgent.Integrations.SlackCollector? Slack { get; }
    DeskDashboard.KvmAgent.Integrations.ClaudeUsageCollector? Claude { get; }

    /// <summary>Agent:ShowTrayIcon. Off: the window opens from the Start menu entry (a second launch).</summary>
    bool ShowTrayIcon { get; }

    /// <summary>The page a second launch asked for (<c>--open launchers</c>), once; null for the default.</summary>
    string? TakeOpenPage();

    /// <summary>Raised (any thread) when another launch asks for the window.</summary>
    event EventHandler? OpenRequested;

    /// <summary>Open the window as soon as the app starts (<c>run --open</c>).</summary>
    bool OpenOnStart { get; }

    /// <summary>The page <c>run --open page</c> opens ("settings"); "overview" by default.</summary>
    string OpenPage { get; }

    /// <summary>Development: render the opened window to this PNG after 3 s (<c>run --snapshot</c>).</summary>
    string? SnapshotPath { get; }

    /// <summary>The tray icon for a look (a .ico stream; drawn by the old tray code until 8.10).</summary>
    Stream TrayIcon(TrayLook look);

    void Exit();

    /// <summary>Self-update from the Pi (Phase 8.9); null until the agent has started.</summary>
    DeskDashboard.KvmAgent.Updates.UpdateService? Update { get; }

    /// <summary>Raised (any thread) for a notification that passed the no-repeat gate.</summary>
    event EventHandler<Notice>? Noticed;

    /// <summary>Shows a notification unless the same one was shown in the last 10 minutes.</summary>
    void Notify(Notice notice);

    /// <summary>A UI bug: logged, and the agent keeps running (its tray, hotkey and reports matter more than a page).</summary>
    void ReportUiError(Exception ex);
}

/// <summary>
/// The agent's Avalonia application (Phase 8.2): Fluent theme following Windows' light/dark setting, accent = this PC's
/// panel colour, no main window until asked (the agent lives in the tray).
/// </summary>
public sealed class AgentApp(IAgentUiHost host) : Application
{
    private AgentTray? _tray;

    public override void Initialize() => ApplyTheme(this, host.Accent);

    /// <summary>Fluent plus the agent design's tokens (also the headless UI tests' app).</summary>
    internal static void ApplyTheme(Application app, string accent)
    {
        app.RequestedThemeVariant = ThemeVariant.Default;
        app.Styles.Add(new FluentTheme());
        // The agent design's tokens (plan/agent-design § Visual system). Accent: this PC's panel colour; darker in the
        // light theme for contrast (the panel's own values are for a dark background).
        var work = accent.Equals("#FFB74D", StringComparison.OrdinalIgnoreCase);
        var accentDark = Color.Parse(work ? "#FFB74D" : "#4FC3F7");
        var accentLight = Color.Parse(work ? "#A35F00" : "#0F7FB8");
        app.Resources["SystemAccentColor"] = accentDark;
        app.Resources.ThemeDictionaries[ThemeVariant.Light] = Tokens("#F3F3F3", "#F9F9F9", "#FFFFFF", "#F6F6F6", "#E5E5E5", accentLight, "#FFFFFF");
        app.Resources.ThemeDictionaries[ThemeVariant.Dark] = Tokens("#202020", "#272727", "#2B2B2B", "#323232", "#3A3A3A", accentDark, "#000000");
    }

    private static ResourceDictionary Tokens(string mica, string layer, string card, string card2, string stroke, Color accent, string onAccent) => new()
    {
        ["AgentMicaBrush"] = new SolidColorBrush(Color.Parse(mica)),
        ["AgentLayerBrush"] = new SolidColorBrush(Color.Parse(layer)),
        ["AgentCardBrush"] = new SolidColorBrush(Color.Parse(card)),
        ["AgentCard2Brush"] = new SolidColorBrush(Color.Parse(card2)),
        ["AgentStrokeBrush"] = new SolidColorBrush(Color.Parse(stroke)),
        ["AgentAccentBrush"] = new SolidColorBrush(accent),
        ["AgentOnAccentBrush"] = new SolidColorBrush(Color.Parse(onAccent)),
    };

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        // An exception in a click handler would otherwise end the whole agent (KVM reports, hotkey, panels).
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            host.ReportUiError(e.Exception);
            e.Handled = true;
        };
        _tray = new AgentTray(this, host);
        if (host.OpenOnStart) _tray.OpenWindow(host.OpenPage);
        if (host.SnapshotPath is { } png)
            DispatcherTimer.RunOnce(() => _tray.Snapshot(png), TimeSpan.FromSeconds(3));
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>Starts Avalonia on this (STA, main) thread and runs until <see cref="Shutdown"/>.</summary>
    public static int Run(IAgentUiHost host, string[] args) =>
        AppBuilder.Configure(() => new AgentApp(host)).UsePlatformDetect().LogToTrace()
            .StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);

    public static void Shutdown() => Dispatcher.UIThread.Post(() =>
        (Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown());
}

/// <summary>Tray icon, menu, left-click flyout, double-click window (agent design 01).</summary>
internal sealed class AgentTray
{
    private readonly IAgentUiHost _host;
    private readonly TrayIcon _icon;
    private readonly NativeMenuItem _switch = new("Switch KVM");
    private readonly NativeMenuItem _update = new("Update") { IsVisible = false };
    private NoticeWindow? _notices;
    private readonly DispatcherTimer _watch = new() { Interval = TimeSpan.FromSeconds(15) };
    private DateTimeOffset? _unreachableSince;
    private readonly ClickSorter _clicks;
    private readonly Dictionary<TrayLook, WindowIcon> _icons = [];
    private MainWindow? _window;
    private TrayFlyout? _flyout;
    private DateTimeOffset _flyoutClosedAt;

    public AgentTray(Application app, IAgentUiHost host)
    {
        _host = host;
        _switch.Click += async (_, _) => await host.SwitchAsync();
        var menu = new NativeMenu
        {
            _switch,
            Item("Open DeskDashboard Agent", () => OpenWindow()),
            _update,
            new NativeMenuItemSeparator(),
            Item("Release stuck keys", () => host.ReleaseStuckKeys()),
            Item("Send test report", () => _ = host.SendTestReportAsync()),
            Item("Open log", () => OpenWindow("about")),
            new NativeMenuItemSeparator(),
            Item("Exit", host.Exit),
        };
        _icon = new TrayIcon { Menu = menu, IsVisible = true, ToolTipText = "DeskDashboard" };
        _clicks = new ClickSorter(TimeSpan.FromMilliseconds(Native.DoubleClickMs()));
        _clicks.Single += (_, _) => Dispatcher.UIThread.Post(ToggleFlyout);
        _clicks.Double += (_, _) => Dispatcher.UIThread.Post(() => { _flyout?.Hide(); OpenWindow(); });
        _icon.Clicked += (_, _) => _clicks.Click();
        TrayIcon.SetIcons(app, [_icon]);
        host.Changed += (_, _) => Dispatcher.UIThread.Post(Refresh);
        host.OpenRequested += (_, _) => Dispatcher.UIThread.Post(() => OpenWindow(host.TakeOpenPage() ?? "overview"));
        host.Noticed += (_, n) => Dispatcher.UIThread.Post(() => (_notices ??= new NoticeWindow(Act)).Show(n));
        _update.Click += (_, _) => _ = UpdateNowAsync();
        if (host.Update is { } update) update.Changed += (_, _) => Dispatcher.UIThread.Post(Refresh);
        _watch.Tick += (_, _) => WatchConnection();
        _watch.Start();
        Refresh();
    }

    private static NativeMenuItem Item(string header, Action click)
    {
        var item = new NativeMenuItem(header);
        item.Click += (_, _) => click();
        return item;
    }

    private void Refresh()
    {
        var s = _host.Status();
        if (!_icons.TryGetValue(s.Tray, out var icon)) _icons[s.Tray] = icon = new WindowIcon(_host.TrayIcon(s.Tray));
        _icon.Icon = icon;
        _icon.ToolTipText = s.Tooltip;
        _icon.IsVisible = _host.ShowTrayIcon;
        _switch.Header = s.OtherPc is { } o ? $"Switch to {o.Name}    ({s.Hotkey})" : "Switch KVM";
        _switch.IsEnabled = s.CanSwitch;
        var up = _host.Update?.Status;
        _update.IsVisible = up is { Available: true } && _host.Update!.CanUpdate;
        _update.Header = up?.State is DeskDashboard.KvmAgent.Updates.UpdateState.Downloading or DeskDashboard.KvmAgent.Updates.UpdateState.Installing ? $"Updating to {up.Version}…" : $"Update to {up?.Version}";
        _flyout?.Update(s);
        _window?.Update(s);
    }

    /// <summary>A notification's action.</summary>
    private void Act(string action)
    {
        if (action == "update") _ = UpdateNowAsync();
        else if (action.StartsWith("open:", StringComparison.Ordinal)) OpenWindow(action[5..]);
    }

    public Task UpdateNowAsync() => AgentUpdate.NowAsync(_host);

    /// <summary>The panel unreachable for more than a minute: say so once (and not again within 10 minutes).</summary>
    private void WatchConnection()
    {
        var s = _host.Status();
        if (s.Reachable) { _unreachableSince = null; return; }
        _unreachableSince ??= DateTimeOffset.UtcNow;
        if (DateTimeOffset.UtcNow - _unreachableSince > TimeSpan.FromMinutes(1))
            _host.Notify(new Notice(NoticeKind.PanelUnreachable, "Can't reach the panel", $"{s.Connection}. The hotkey and the panel's buttons won't work until it's back.", "open:overview", "Open", StatusTone.Warn));
    }

    private void ToggleFlyout()
    {
        if (_flyout is { IsVisible: true }) { _flyout.Hide(); return; }
        if (DateTimeOffset.UtcNow - _flyoutClosedAt < TimeSpan.FromMilliseconds(300)) return; // the click that closed it
        if (_flyout is null)
        {
            _flyout = new TrayFlyout(_host, OpenWindow);
            _flyout.Hidden += (_, _) => _flyoutClosedAt = DateTimeOffset.UtcNow;
        }
        _flyout.Update(_host.Status());
        _flyout.ShowNearTray();
    }

    /// <summary>Development: the main window's content as a PNG (only the agent's own window, never the screen).</summary>
    public void Snapshot(string path)
    {
        if (_window is not { } w) return;
        Render(w, path);
        // A long page: also its end, as path-end.png.
        if (Avalonia.VisualTree.VisualExtensions.FindAncestorOfType<ScrollViewer>(w.PageContent) is { } scroll && scroll.Extent.Height > scroll.Viewport.Height)
        {
            scroll.ScrollToEnd();
            DispatcherTimer.RunOnce(() => Render(w, Path.ChangeExtension(path, null) + "-end.png"), TimeSpan.FromMilliseconds(500));
        }
    }

    private static void Render(Window w, string path)
    {
        var size = new PixelSize((int)w.Bounds.Width, (int)w.Bounds.Height);
        using var bitmap = new Avalonia.Media.Imaging.RenderTargetBitmap(size, new Vector(96, 96));
        bitmap.Render(w);
        bitmap.Save(path, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    }

    public void OpenWindow(string page = "overview")
    {
        if (_window is null)
        {
            _window = new MainWindow(_host);
            _window.Closed += (_, _) => _window = null;
            _window.Show();
        }
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Update(_host.Status());
        _window.Navigate(page);
        _window.Activate();
    }
}

/// <summary>"Update now", from the tray, a notification or the window.</summary>
internal static class AgentUpdate
{
    /// <summary>Installs the update the Pi offers; the agent exits when the installer has taken over.</summary>
    public static async Task NowAsync(IAgentUiHost host)
    {
        if (host.Update is not { } update) return;
        var version = update.Status.Version;
        if (await update.InstallAsync())
        {
            host.Notify(new Notice(NoticeKind.Updated, $"Updating to {version}…", "The agent restarts in a few seconds, with your settings, launchers and panels.", Key: "installing"));
            DispatcherTimer.RunOnce(host.Exit, TimeSpan.FromSeconds(1));
            return;
        }
        host.Notify(new Notice(NoticeKind.UpdateFailed, "The update didn't install", update.Status.Message ?? "Try again later.", "open:about", "Details", StatusTone.Bad, Key: update.Status.Message));
    }
}

/// <summary>The left-click status flyout (agent design 01 § B): both PCs, Switch, volume, at a glance.</summary>
internal sealed class TrayFlyout : Window
{
    private readonly IAgentUiHost _host;
    private readonly TextBlock _sub = Ui.Caption("");
    private readonly Border _thisCard = new();
    private readonly Border _otherCard = new();
    private readonly Button _switch;
    private readonly TextBlock _switchResult = Ui.Caption("");
    private readonly Slider _volume = new() { Minimum = 0, Maximum = 100, Width = 230 };
    private readonly TextBlock _volumeText = new() { Width = 30, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _glance = new() { Spacing = 2 };
    private bool _updating;

    public event EventHandler? Hidden;

    public TrayFlyout(IAgentUiHost host, Action<string> openWindow)
    {
        _host = host;
        WindowDecorations = WindowDecorations.BorderOnly;
        CanResize = false;
        ShowInTaskbar = false;
        Topmost = true;
        Width = 380;
        this.Bind(BackgroundProperty, this.GetResourceObservable("AgentCardBrush"));
        SizeToContent = SizeToContent.Height;
        Title = "DeskDashboard";
        _switch = new Button { HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, Height = 36, Classes = { "accent" } };
        _switch.Click += async (_, _) => _switchResult.Text = await host.SwitchAsync();
        _volume.PropertyChanged += (_, e) =>
        {
            if (e.Property != RangeBase.ValueProperty || _updating) return;
            _volumeText.Text = ((int)_volume.Value).ToString();
            _ = host.SetVolumeAsync((int)_volume.Value);
        };
        var open = Ui.IconButton("Open the agent", Ui.Glyph.OpenWindow, () => { Hide(); openWindow("overview"); });
        var settings = Ui.IconButton("Settings", Ui.Glyph.Settings, () => { Hide(); openWindow("settings"); });
        Content = new StackPanel
        {
            Margin = new Thickness(16),
            Spacing = 12,
            Children =
            {
                new DockPanel { Children = { Dock(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -4, -6, 0), Children = { open, settings } }, Avalonia.Controls.Dock.Right),
                    new StackPanel { Children = { new TextBlock { Text = "DeskDashboard", FontWeight = FontWeight.SemiBold }, _sub } } } },
                new UniformGrid { Columns = 2, ColumnSpacing = 8, Children = { _thisCard, _otherCard } },
                new StackPanel { Spacing = 6, Children = { _switch, _switchResult } },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { new TextBlock { Text = Ui.Glyph.Volume, FontFamily = Ui.Glyph.Font, FontSize = 16, VerticalAlignment = VerticalAlignment.Center }, _volume, _volumeText } },
                new Separator(),
                _glance,
            },
        };
        SizeChanged += (_, _) => { if (IsVisible) Place(); };
        Deactivated += (_, _) => Hide();
        KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Escape) Hide(); };
    }

    private static Control Dock(Control c, Avalonia.Controls.Dock d) { DockPanel.SetDock(c, d); return c; }

    public new void Hide()
    {
        if (!IsVisible) return;
        base.Hide();
        Hidden?.Invoke(this, EventArgs.Empty);
    }

    public void Update(AgentStatus s)
    {
        _sub.Text = s.Connection;
        _thisCard.Child = null; _otherCard.Child = null;
        Ui.FillPcCard(_thisCard, s.ThisPc, filled: s.ThisPc.HasKeyboard);
        if (s.OtherPc is { } o) Ui.FillPcCard(_otherCard, o, filled: o.HasKeyboard);
        _switch.Content = s.OtherPc is { } t ? $"Switch to {t.Name}" : "Switch KVM";
        _switch.IsEnabled = s.CanSwitch;
        _switchResult.Text = $"or press {s.Hotkey}";
        _updating = true;
        _volume.IsEnabled = s.Audio is not null;
        _volume.Value = s.Audio?.Volume ?? 0;
        _volumeText.Text = s.Audio is { } a ? (a.Muted ? "Muted" : a.Volume.ToString()) : "—";
        _updating = false;
        _glance.Children.Clear();
        foreach (var (label, value) in new[] { ("On the panel", s.PanelLine), ("Slack", s.SlackLine), ("Claude Code", s.ClaudeLine) })
            _glance.Children.Add(new DockPanel { Margin = new Thickness(0, 4), Children = { Dock(Ui.Caption(value), Avalonia.Controls.Dock.Right), new TextBlock { Text = label } } });
    }

    /// <summary>Above the tray: the bottom-right corner of the work area of the screen the cursor is on.</summary>
    public void ShowNearTray()
    {
        _screen = Screens.ScreenFromPoint(Native.CursorPosition()) ?? Screens.Primary;
        Place();   // before showing, with the last known size, so it doesn't appear mid-screen first
        Show();
        Place();
        Activate();
    }

    private Screen? _screen;
    private Size _lastSize = new(380, 440);

    /// <summary>
    /// Pins the flyout's bottom-right corner above the tray. On the first show the height isn't known until layout
    /// (SizeToContent), so this runs again on every size change while visible.
    /// </summary>
    private void Place()
    {
        if (_screen is not { } screen) return;
        var size = FrameSize is { Height: > 0 } f ? f : Bounds is { Height: > 0 } b ? b.Size : _lastSize;
        _lastSize = size;
        var area = screen.WorkingArea;
        var scale = screen.Scaling;
        Position = new PixelPoint(area.Right - (int)Math.Ceiling(size.Width * scale) - (int)(12 * scale),
            area.Bottom - (int)Math.Ceiling(size.Height * scale) - (int)(12 * scale));
    }
}

/// <summary>The main window (agent design 02): navigation, and the pages as they're built.</summary>
internal sealed class MainWindow : Window
{
    private readonly IAgentUiHost _host;
    private readonly ListBox _nav = new() { Width = 220, Margin = new Thickness(8) };
    private readonly ContentControl _page = new() { Margin = new Thickness(28, 20, 28, 20) };
    private readonly OverviewPage _overview;
    private SettingsPage? _settings;
    private LaunchersPage? _launchers;
    private PanelsPage? _panels;
    private IntegrationsPage? _integrations;
    private AboutPage? _about;
    private readonly ContentControl _footer = new();
    private static readonly (string Id, string Label)[] Pages =
    [
        ("overview", "Overview"), ("launchers", "Launchers"), ("panels", "Panels"),
        ("integrations", "Integrations"), ("settings", "Settings"), ("about", "About & logs"),
    ];

    public MainWindow(IAgentUiHost host)
    {
        _host = host;
        _overview = new OverviewPage(host);
        Title = "DeskDashboard Agent";
        Width = 1320; Height = 860; MinWidth = 900; MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        this.Bind(BackgroundProperty, this.GetResourceObservable("AgentMicaBrush"));
        foreach (var (id, label) in Pages) _nav.Items.Add(new ListBoxItem { Content = label, Tag = id, Padding = new Thickness(12, 8) });
        _nav.SelectionChanged += (_, _) => OnNavigate();
        var inner = new DockPanel();
        DockPanel.SetDock(_footer, Avalonia.Controls.Dock.Bottom);
        inner.Children.Add(_footer);
        inner.Children.Add(new ScrollViewer { Content = _page });
        var content = new Border
        {
            CornerRadius = new CornerRadius(8, 0, 0, 0),
            BorderThickness = new Thickness(1, 1, 0, 0),
            ClipToBounds = true,
            Child = inner,
        };
        Closing += OnClosing;
        content.Bind(Border.BackgroundProperty, content.GetResourceObservable("AgentLayerBrush"));
        content.Bind(Border.BorderBrushProperty, content.GetResourceObservable("AgentStrokeBrush"));
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        grid.Children.Add(_nav);
        Grid.SetColumn(content, 1);
        grid.Children.Add(content);
        Content = grid;
        Navigate("overview");
    }

    /// <summary>The page's content inside its scroll viewer (development snapshots).</summary>
    public Control PageContent => _page;

    public void Navigate(string page) =>
        _nav.SelectedItem = _nav.Items.OfType<ListBoxItem>().FirstOrDefault(i => (string?)i.Tag == page) ?? _nav.Items[0];

    public void Update(AgentStatus s)
    {
        _overview.Update(s);
        _settings?.UpdateStatus(s);
    }

    /// <summary>
    /// Leaving a page with unsaved changes asks first (agent design 08 § D): Save, Don't save, or Cancel (stay).
    /// True when it's fine to leave.
    /// </summary>
    private async Task<bool> MayLeaveAsync()
    {
        if (_page.Content is not IEditingPage { Dirty: true } editing) return true;
        var answer = await new UnsavedDialog(editing.What, editing.Summary).ShowDialog<string?>(this);
        switch (answer)
        {
            case "save": return editing.Save();
            case "discard": editing.Revert(); return true;
            default: return false;
        }
    }

    private bool _closingChecked;

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_closingChecked || _page.Content is not IEditingPage { Dirty: true }) return;
        e.Cancel = true;
        if (!await MayLeaveAsync()) return;
        _closingChecked = true;
        Close();
    }

    private string _current = "overview";
    private bool _reverting;

    private async void OnNavigate()
    {
        if (_reverting) return;
        var page = (_nav.SelectedItem as ListBoxItem)?.Tag as string ?? "overview";
        if (page == _current && _page.Content is not null) return;
        if (!await MayLeaveAsync())
        {
            _reverting = true;
            Navigate(_current);
            _reverting = false;
            return;
        }
        _current = page;
        Show(page);
    }

    private void Show(string page)
    {
        _page.Content = page switch
        {
            "overview" => _overview,
            "launchers" when _host.Launchers is { } store && _host.Shell is { } shell => _launchers ??= new LaunchersPage(store, shell),
            "panels" when _host.Panels is { } panels && _host.PanelService is { } service => _panels ??= new PanelsPage(_host, panels, service, _host.Launchers),
            "integrations" when _host.Integrations is { } integrations && _host.Slack is { } slack && _host.Claude is { } claude =>
                _integrations ??= new IntegrationsPage(_host, integrations, slack, claude),
            "launchers" or "panels" or "integrations" => Ui.MovingPage(Pages.First(p => p.Id == page).Label,
                "This page is being rebuilt here. Until then, the existing editor has it.", "Open the editor", () => _host.OpenEditor(page)),
            "settings" when _host.Settings is { } settings => _settings ??= new SettingsPage(_host, settings),
            "settings" => Ui.MovingPage("Settings", "The agent is still starting.", "Open config folder", _host.OpenConfigFolder),
            _ => _about ??= new AboutPage(_host),
        };
        if (page == "overview") _overview.Update(_host.Status());
        _footer.Content = (_page.Content as IEditingPage)?.SaveBar;
    }
}

/// <summary>Overview (agent design 02): is it working?</summary>
internal sealed class OverviewPage : UserControl
{
    private readonly IAgentUiHost _host;
    private readonly TextBlock _headline = Ui.Caption("");
    private readonly Border _thisCard = new(), _otherCard = new();
    private readonly Button _switch = new() { Classes = { "accent" } };
    private readonly TextBlock _hotkey = Ui.Caption("");
    private readonly StackPanel _rows = new() { Spacing = 4 };
    private readonly TextBlock _result = Ui.Caption("");
    private readonly ContentControl _update = new() { Margin = new Thickness(0, 12, 0, 0) };

    public OverviewPage(IAgentUiHost host)
    {
        _host = host;
        _switch.Click += async (_, _) => _result.Text = await host.SwitchAsync();
        Content = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = "Overview", FontSize = 28, FontWeight = FontWeight.SemiBold },
                _headline,
                Ui.Section("KVM"),
                new UniformGrid { Columns = 2, ColumnSpacing = 12, Children = { _thisCard, _otherCard } },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { _switch, _hotkey } },
                _update,
                Ui.Section("This PC"),
                _rows,
                Ui.Section("Quick actions"),
                new WrapPanel
                {
                    Children =
                    {
                        Ui.Button("Send test report", async () => _result.Text = await host.SendTestReportAsync()),
                        Ui.Button("Release stuck keys", () => _result.Text = host.ReleaseStuckKeys()),
                        Ui.Button("Open log", host.OpenLog),
                    },
                },
                _result,
            },
        };
    }

    /// <summary>"Update ready" with Update now, while the Pi has a newer agent (agent design 06 § B).</summary>
    private Control? UpdateCard()
    {
        if (_host.Update is not { Status: { Available: true } st } update) return null;
        var busy = st.State is DeskDashboard.KvmAgent.Updates.UpdateState.Downloading or DeskDashboard.KvmAgent.Updates.UpdateState.Installing;
        var now = Ui.Button(busy ? "Updating…" : "Update now", () => AgentUpdate.NowAsync(_host));
        now.Classes.Add("accent");
        now.IsEnabled = !busy && update.CanUpdate;
        now.Margin = new Thickness(0);
        var text = st.State == DeskDashboard.KvmAgent.Updates.UpdateState.Failed ? st.Message ?? "The update didn't install."
            : update.CanUpdate ? $"The panel has a newer agent ({update.CurrentVersion} now). Takes about 10 seconds; the agent restarts and keeps your launchers, panels and settings."
            : st.Message ?? "";
        var dock = new DockPanel();
        DockPanel.SetDock(now, Avalonia.Controls.Dock.Right);
        dock.Children.Add(now);
        dock.Children.Add(new StackPanel { Margin = new Thickness(0, 0, 12, 0), Children = { new TextBlock { Text = $"Update ready: {st.Version}", FontWeight = FontWeight.SemiBold }, Ui.Caption(text) } });
        var color = Ui.ToneColor(st.State == DeskDashboard.KvmAgent.Updates.UpdateState.Failed ? StatusTone.Bad : StatusTone.Info);
        return new Border { Child = dock, Padding = new Thickness(16, 12), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), Background = new SolidColorBrush(color, 0.12), BorderBrush = new SolidColorBrush(color, 0.45) };
    }

    public void Update(AgentStatus s)
    {
        _headline.Text = s.Headline;
        Ui.FillPcCard(_thisCard, s.ThisPc, filled: s.ThisPc.HasKeyboard);
        if (s.OtherPc is { } o) Ui.FillPcCard(_otherCard, o, filled: o.HasKeyboard);
        _switch.Content = s.OtherPc is { } t ? $"Switch to {t.Name}" : "Switch KVM";
        _switch.IsEnabled = s.CanSwitch;
        _hotkey.Text = $"Hotkey {s.Hotkey}";
        _update.Content = UpdateCard();
        _rows.Children.Clear();
        _rows.Children.Add(Ui.Row("Panel", s.Connection, s.Reachable ? ("Connected", StatusTone.Ok) : ("Unreachable", StatusTone.Bad)));
        _rows.Children.Add(Ui.Row("On the panel now", s.PanelLine, null));
        _rows.Children.Add(Ui.Row("Volume", s.Audio is { } a ? $"{a.DeviceName ?? "Default device"} · {(a.Muted ? "muted" : $"{a.Volume}")}" : "No volume control", null));
        _rows.Children.Add(Ui.Row("Slack", s.SlackLine, null));
        _rows.Children.Add(Ui.Row("Claude Code", s.ClaudeLine, null));
    }
}

/// <summary>Small builders for the code-built views.</summary>
internal static class Ui
{
    public static TextBlock Caption(string text) => new() { Text = text, Opacity = 0.75, FontSize = 12, TextWrapping = TextWrapping.Wrap };

    public static TextBlock Section(string text) => new() { Text = text, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 16, 0, 4) };

    public static Button Button(string text, Action click)
    {
        var b = new Button { Content = text, Margin = new Thickness(0, 0, 8, 8) };
        b.Click += (_, _) => click();
        return b;
    }

    public static Button Button(string text, Func<Task> click)
    {
        var b = new Button { Content = text, Margin = new Thickness(0, 0, 8, 8) };
        b.Click += async (_, _) => await click();
        return b;
    }

    /// <summary>Icons from the Windows icon font (Segoe Fluent Icons on Windows 11, MDL2 Assets on 10): same box, same baseline.</summary>
    public static class Glyph
    {
        public const string OpenWindow = "";
        public const string Settings = "";
        public const string Volume = "";
        public static readonly FontFamily Font = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    }

    public static Button IconButton(string tip, string glyph, Action click)
    {
        var b = new Button
        {
            Content = new TextBlock { Text = glyph, FontFamily = Glyph.Font, FontSize = 16, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            Width = 32, Height = 32, Padding = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(4),
        };
        ToolTip.SetTip(b, tip);
        b.Click += (_, _) => click();
        return b;
    }

    public static Border Card(Control child)
    {
        var b = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(16, 12), BorderThickness = new Thickness(1), Child = child };
        b.Bind(Border.BackgroundProperty, b.GetResourceObservable("AgentCardBrush"));
        b.Bind(Border.BorderBrushProperty, b.GetResourceObservable("AgentStrokeBrush"));
        return b;
    }

    public static Control Row(string title, string detail, (string Text, StatusTone Tone)? pill)
    {
        var dock = new DockPanel { MinHeight = 44 };
        if (pill is { } p)
        {
            var tag = Pill(p.Text, p.Tone);
            DockPanel.SetDock(tag, Avalonia.Controls.Dock.Right);
            dock.Children.Add(tag);
        }
        dock.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { new TextBlock { Text = title }, Caption(detail) } });
        return Card(dock);
    }

    public static Color ToneColor(StatusTone tone) => tone switch
    {
        StatusTone.Ok => Color.Parse("#6CCB5F"), StatusTone.Warn => Color.Parse("#FCE100"), StatusTone.Bad => Color.Parse("#FF99A4"),
        StatusTone.Info => Color.Parse("#99EBFF"), _ => Color.Parse("#8B8B8B"),
    };

    public static Border Pill(string text, StatusTone tone)
    {
        var pill = new Border { CornerRadius = new CornerRadius(11), Padding = new Thickness(8, 2), VerticalAlignment = VerticalAlignment.Center };
        SetPill(pill, text, tone);
        return pill;
    }

    public static void SetPill(Border pill, string text, StatusTone tone)
    {
        var color = ToneColor(tone);
        pill.Background = new SolidColorBrush(color, 0.18);
        pill.Child = new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = new SolidColorBrush(color) };
    }

    /// <summary>A recessed area under a setting (the device list, a result).</summary>
    public static Border Inset(Control child)
    {
        var b = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(16, 10), Margin = new Thickness(0, 0, 0, 4), Child = child };
        b.Bind(Border.BackgroundProperty, b.GetResourceObservable("AgentCard2Brush"));
        return b;
    }

    /// <summary>An icon and words for a button ("+ Add").</summary>
    public static Control IconLabel(string glyph, string text) => new StackPanel
    {
        Orientation = Orientation.Horizontal, Spacing = 8,
        Children = { GlyphText(glyph, 14), new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center } },
    };

    public static TextBlock GlyphText(string glyph, double size) =>
        new() { Text = glyph, FontFamily = Glyph.Font, FontSize = size, VerticalAlignment = VerticalAlignment.Center };

    /// <summary>"Ctrl+Alt+Win+K" as key caps.</summary>
    public static Control KeyChips(string keys)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        var parts = keys.Split('+');
        for (var i = 0; i < parts.Length; i++)
        {
            if (i > 0) row.Children.Add(new TextBlock { Text = "+", Opacity = 0.6, VerticalAlignment = VerticalAlignment.Center });
            var cap = new Border
            {
                CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1, 1, 1, 2), Padding = new Thickness(7, 1), MinWidth = 24,
                Child = new TextBlock { Text = parts[i], FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center },
            };
            cap.Bind(Border.BackgroundProperty, cap.GetResourceObservable("AgentCardBrush"));
            cap.Bind(Border.BorderBrushProperty, cap.GetResourceObservable("AgentStrokeBrush"));
            row.Children.Add(cap);
        }
        return row;
    }

    /// <summary>A destructive action's button (Uninstall).</summary>
    public static void Danger(Button b)
    {
        b.Background = new SolidColorBrush(Color.Parse("#C42B1C"));
        b.Foreground = Brushes.White;
    }

    /// <summary>A PC card: filled with the accent when it has the keyboard, outlined otherwise (as the panel's KVM buttons).</summary>
    public static void FillPcCard(Border card, PcStatus pc, bool filled)
    {
        card.CornerRadius = new CornerRadius(8);
        card.Padding = new Thickness(12);
        card.BorderThickness = new Thickness(1);
        var name = new TextBlock { Text = pc.Name, FontSize = 18, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 8, 0, 0) };
        var top = new DockPanel();
        var tag = pc.IsThisPc ? (Control)new TextBlock { Text = "This PC", FontSize = 12, FontWeight = FontWeight.SemiBold } : Pill(pc.State, pc.Tone);
        DockPanel.SetDock(tag, Avalonia.Controls.Dock.Right);
        top.Children.Add(tag);
        top.Children.Add(new TextBlock { Text = "🖥", FontSize = 18 });
        card.Child = new StackPanel { Children = { top, name, Caption(pc.HasKeyboard ? "Has the keyboard" : pc.Detail) } };
        if (filled)
        {
            card.Bind(Border.BackgroundProperty, card.GetResourceObservable("AgentAccentBrush"));
            card.Bind(TextElement.ForegroundProperty, card.GetResourceObservable("AgentOnAccentBrush"));
            card.BorderBrush = Brushes.Transparent;
        }
        else
        {
            card.Bind(Border.BackgroundProperty, card.GetResourceObservable("AgentCard2Brush"));
            card.Bind(Border.BorderBrushProperty, card.GetResourceObservable("AgentStrokeBrush"));
            card.ClearValue(TextElement.ForegroundProperty);
        }
    }

    /// <summary>A page that isn't ported yet: says so and opens the old place.</summary>
    public static Control MovingPage(string title, string text, string action, Action click) => new StackPanel
    {
        Spacing = 12,
        Children =
        {
            new TextBlock { Text = title, FontSize = 28, FontWeight = FontWeight.SemiBold },
            Card(new StackPanel { Spacing = 12, Children = { new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, Button(action, click) } }),
        },
    };
}

internal static class Native
{
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern uint GetDoubleClickTime();
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);
    private struct POINT { public int X, Y; }

    public static uint DoubleClickMs() => Math.Clamp(GetDoubleClickTime(), 200u, 900u);

    public static PixelPoint CursorPosition() => GetCursorPos(out var p) ? new PixelPoint(p.X, p.Y) : default;
}
