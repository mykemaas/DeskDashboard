using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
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
using Brushes = Avalonia.Media.Brushes;
using Color = Avalonia.Media.Color;
using FontFamily = Avalonia.Media.FontFamily;
using ToolTip = Avalonia.Controls.ToolTip;
using NumericUpDown = Avalonia.Controls.NumericUpDown;
using KeyEventArgs = Avalonia.Input.KeyEventArgs;
using Key = Avalonia.Input.Key;

namespace DeskDashboard.KvmAgent.Ui;

/// <summary>
/// Settings (agent design 06 § A, Phase 8.3): everything that was hand-edited in appsettings.json. Each change is
/// saved at once (with a backup) and applied live where the agent can; the address and token restart the agent.
/// </summary>
internal sealed class SettingsPage : UserControl
{
    private readonly IAgentUiHost _host;
    private readonly IAgentSettings _settings;
    private readonly StackPanel _body = new() { Spacing = 4 };
    private readonly Border _message = new() { IsVisible = false, CornerRadius = new CornerRadius(6), Padding = new Thickness(12, 8) };
    private Border _connection = Ui.Pill("…", StatusTone.Neutral);
    private readonly StackPanel _devices = new();
    private readonly DispatcherTimer _usbTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private IReadOnlyDictionary<string, UsbDevice> _present = new Dictionary<string, UsbDevice>();

    public SettingsPage(IAgentUiHost host, IAgentSettings settings)
    {
        _host = host;
        _settings = settings;
        Content = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = "Settings", FontSize = 28, FontWeight = FontWeight.SemiBold },
                Ui.Caption("Changes apply at once."),
                _message,
                _body,
            },
        };
        _usbTimer.Tick += async (_, _) => await RefreshDevicesAsync();
        AttachedToVisualTree += async (_, _) => { Build(); _usbTimer.Start(); await RefreshDevicesAsync(); };
        DetachedFromVisualTree += (_, _) => _usbTimer.Stop();
    }

    public void UpdateStatus(AgentStatus s)
    {
        var (text, tone) = s.Reachable ? ("Connected", StatusTone.Ok) : ("Unreachable", StatusTone.Bad);
        Ui.SetPill(_connection, text, tone);
    }

    private void Say(string? text, StatusTone tone = StatusTone.Ok)
    {
        _message.IsVisible = !string.IsNullOrEmpty(text);
        if (text is null) return;
        var color = Ui.ToneColor(tone);
        _message.Background = new SolidColorBrush(color, 0.15);
        _message.BorderBrush = new SolidColorBrush(color, 0.5);
        _message.BorderThickness = new Thickness(1);
        _message.Child = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
    }

    /// <summary>Saves one change and rebuilds the page from what was saved; says what's wrong otherwise.</summary>
    private bool Save(Action<AgentOptions> change, string done)
    {
        var problem = _settings.Save(change);
        Say(problem ?? done, problem is null ? StatusTone.Ok : StatusTone.Bad);
        Build();
        return problem is null;
    }

    private void Build()
    {
        var o = _settings.Current;
        var name = _host.Status().ThisPcName;
        _body.Children.Clear();
        _connection = Ui.Pill("…", StatusTone.Neutral);
        UpdateStatus(_host.Status());

        // ---- Connection
        _body.Children.Add(Ui.Section("Connection"));
        _body.Children.Add(Row(Glyphs.Plug, "Panel address", Ui.Caption("The Pi's address on your network"),
            new TextBlock { Text = o.DashboardUrl, VerticalAlignment = VerticalAlignment.Center, FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace") },
            _connection, Ui.Button("Change…", ChangeConnectionAsync)));
        _body.Children.Add(Row(Glyphs.Key, "Agent token", Ui.Caption($"Proves to the panel that this is {name}. From the admin site's KVM page."),
            new TextBlock { Text = AgentSettingsFile.Mask(o.Token), VerticalAlignment = VerticalAlignment.Center, Opacity = 0.75 },
            Ui.Button("Replace…", ChangeConnectionAsync)));
        _body.Children.Add(Row(Glyphs.Download, "Import from a downloaded package", Ui.Caption("Takes the address, token and this PC's name from the admin site's download (the .zip, or its appsettings.json)"),
            Ui.Button("Choose file…", ImportAsync)));

        // ---- This PC
        _body.Children.Add(Ui.Section("This PC"));
        // The name the panel shows (the Pi keeps it; renaming here goes through the Pi).
        var shown = _host.Status().ThisPcName;
        var nameBox = new TextBox { Text = shown, Width = 200, MaxLength = DeskDashboard.Contracts.AgentNameDto.MaxLength, PlaceholderText = o.MachineId, VerticalAlignment = VerticalAlignment.Center };
        var renaming = false;
        async void CommitName()
        {
            var text = nameBox.Text?.Trim() ?? "";
            if (renaming || text == shown) return;
            renaming = true;
            nameBox.IsEnabled = false;
            var problem = await _settings.RenameAsync(text);
            renaming = false;
            nameBox.IsEnabled = true;
            if (problem is null) { shown = text; Say($"Renamed to {text} on the panel."); }
            else { Say(problem, StatusTone.Bad); nameBox.Text = shown; }
        }
        nameBox.LostFocus += (_, _) => CommitName();
        nameBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) CommitName(); };
        var accent = new Border { Width = 20, Height = 20, CornerRadius = new CornerRadius(10), VerticalAlignment = VerticalAlignment.Center };
        accent.Bind(Border.BackgroundProperty, accent.GetResourceObservable("AgentAccentBrush"));
        _body.Children.Add(Row(Glyphs.Pc, "Name on the panel", Ui.Caption($"Id {o.MachineId} · colour set on the admin site"), nameBox, accent));

        var reset = new Button { Content = "Reset", Padding = new Thickness(4, 0), Background = Brushes.Transparent, BorderThickness = new Thickness(0), FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        reset.Bind(ForegroundProperty, reset.GetResourceObservable("AgentAccentBrush"));
        reset.IsVisible = o.ToggleHotkey != HotkeyText.Default;
        reset.Click += (_, _) => Save(x => x.ToggleHotkey = HotkeyText.Default, $"Hotkey back to {HotkeyText.Default}.");
        var hotkeyCaption = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children = { Ui.Caption($"Switches the KVM from either PC's keyboard · default {HotkeyText.Default}"), reset },
        };
        var hotkeyButton = new Button { Content = Ui.KeyChips(o.ToggleHotkey), MinWidth = 200, HorizontalContentAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(hotkeyButton, "Click, then press the new keys");
        hotkeyButton.Click += async (_, _) => await RecordHotkeyAsync();
        var (hkText, hkTone) = _settings.HotkeyState switch
        {
            HotkeyRegistration.Registered => ("Registered", StatusTone.Ok),
            HotkeyRegistration.Taken => ("Taken by another app", StatusTone.Bad),
            HotkeyRegistration.Paused => ("Paused", StatusTone.Neutral),
            _ => ("Not a valid hotkey", StatusTone.Bad),
        };
        _body.Children.Add(Row(Glyphs.Keyboard, "Switch hotkey", hotkeyCaption, hotkeyButton, Ui.Pill(hkText, hkTone)));

        _body.Children.Add(Row(Glyphs.Usb, "KVM devices", Ui.Caption("The USB devices that move with the KVM. When they're here, this PC has the keyboard."),
            Ui.Button("Find devices…", FindDevicesAsync)));
        _body.Children.Add(_devices);
        BuildDevices();

        // ---- Startup and tray
        _body.Children.Add(Ui.Section("Startup and tray"));
        var signIn = new ToggleSwitch { OnContent = "On", OffContent = "Off", IsEnabled = false, VerticalAlignment = VerticalAlignment.Center };
        var signInCaption = Ui.Caption($"Task Scheduler: \"{Installer.TaskName}\"");
        _ = LoadSignInAsync(signIn, signInCaption);
        _body.Children.Add(Row(Glyphs.Power, "Start when I sign in", signInCaption, signIn));
        var tray = new ToggleSwitch { OnContent = "On", OffContent = "Off", IsChecked = o.ShowTrayIcon, VerticalAlignment = VerticalAlignment.Center };
        tray.IsCheckedChanged += (_, _) =>
        {
            var on = tray.IsChecked == true;
            if (on != _settings.Current.ShowTrayIcon)
                Save(x => x.ShowTrayIcon = on, on ? "The tray icon is back." : "Tray icon hidden. Open the agent from the Start menu (\"DeskDashboard Agent\").");
        };
        _body.Children.Add(Row(Glyphs.Pin, "Show the tray icon", Ui.Caption("Off: open the agent from the Start menu instead"), tray));

        // ---- Advanced
        _body.Children.Add(Ui.Section("Advanced"));
        _body.Children.Add(Timing(o));
        _body.Children.Add(Row(Glyphs.Folder, "Settings file", Ui.Caption(_settings.ConfigPath), Ui.Button("Open folder", _host.OpenConfigFolder)));
        var uninstall = Ui.Button("Uninstall…", UninstallAsync);
        Ui.Danger(uninstall);
        _body.Children.Add(Row(Glyphs.Delete, "Uninstall the agent", Ui.Caption("Removes the agent, its sign-in task and its Start menu entry. Keeps your launchers and panels unless you choose otherwise."), uninstall));
    }

    // ---- connection

    private async Task ChangeConnectionAsync()
    {
        var o = _settings.Current;
        var dialog = new ConnectionDialog(_settings, o.DashboardUrl);
        if (await dialog.ShowDialog<(string Url, string Token)?>(Owner) is not { } r) return;
        var token = r.Token.Length > 0 ? r.Token : o.Token;
        if (r.Url == o.DashboardUrl && token == o.Token) { Say("Nothing changed."); return; }
        Save(x => { x.DashboardUrl = r.Url; x.Token = token; }, "Saved. The agent restarts to connect…");
    }

    private async Task ImportAsync()
    {
        var files = await Owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose this PC's agent package",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Agent package (.zip or appsettings.json)") { Patterns = ["*.zip", "*.json"] }],
        });
        if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path) return;
        var result = _settings.ImportPackage(path);
        Say(result, result.StartsWith("Imported", StringComparison.Ordinal) ? StatusTone.Ok : StatusTone.Bad);
        Build();
    }

    // ---- hotkey

    private async Task RecordHotkeyAsync()
    {
        var dialog = new HotkeyRecorderDialog(_settings);
        if (await dialog.ShowDialog<string?>(Owner) is not { } keys) return;
        if (keys == _settings.Current.ToggleHotkey) { Build(); return; }
        if (Save(x => x.ToggleHotkey = keys, $"Hotkey is now {keys}.") && _settings.HotkeyState == HotkeyRegistration.Taken)
            Say($"Saved, but another app already uses {keys}: Windows didn't give it to the agent. Pick another, or Reset.", StatusTone.Warn);
    }

    // ---- devices

    private async Task RefreshDevicesAsync()
    {
        try { _present = await _settings.UsbDevicesAsync(); }
        catch (Exception ex) when (ex is System.Management.ManagementException or COMException or UnauthorizedAccessException) { return; }
        BuildDevices();
    }

    private void BuildDevices()
    {
        _devices.Children.Clear();
        var list = _settings.Current.Devices;
        if (list.Count == 0)
        {
            _devices.Children.Add(Ui.Inset(Ui.Caption("No devices yet: this PC can't tell when it has the keyboard. Use Find devices.")));
            return;
        }
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,180,100,90,36"), Margin = new Thickness(44, 0, 0, 0) };
        void Cell(Control c, int row, int col) { Grid.SetRow(c, row); Grid.SetColumn(c, col); c.VerticalAlignment = VerticalAlignment.Center; c.Margin = new Thickness(0, 3, 8, 3); grid.Children.Add(c); }
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        var headers = new[] { "Device", "Counts as", "USB id", "Right now" };
        for (var i = 0; i < headers.Length; i++) Cell(new TextBlock { Text = headers[i], FontSize = 12, Opacity = 0.6 }, 0, i);
        for (var i = 0; i < list.Count; i++)
        {
            var d = list[i];
            var index = i;
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var here = _present.Values.FirstOrDefault(u => d.Matches(u.Vid, u.Pid));
            var known = here?.Name;
            Cell(new TextBlock { Text = known ?? "Not here right now", Opacity = known is null ? 0.6 : 1, TextTrimming = TextTrimming.CharacterEllipsis }, i + 1, 0);
            var role = new ComboBox { ItemsSource = DeviceRoles.All.Select(r => r.Label).ToList(), SelectedItem = DeviceRoles.Label(d.Role), MinWidth = 170, FontSize = 12 };
            role.SelectionChanged += (_, _) =>
            {
                var picked = DeviceRoles.All.FirstOrDefault(r => r.Label == role.SelectedItem as string).Role;
                if (picked is null || picked.Equals(d.Role, StringComparison.OrdinalIgnoreCase)) return;
                Save(x => x.Devices[index].Role = picked, $"{d.Vid}:{d.Pid} now counts as {DeviceRoles.Label(picked).ToLowerInvariant()}.");
            };
            Cell(role, i + 1, 1);
            Cell(new TextBlock { Text = $"{d.Vid}:{d.Pid}", FontSize = 12, Opacity = 0.75, FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace") }, i + 1, 2);
            var presence = here is not null ? Ui.Pill("Present", StatusTone.Ok) : Ui.Pill("Away", StatusTone.Neutral);
            Cell(presence, i + 1, 3);
            presence.HorizontalAlignment = HorizontalAlignment.Left;
            var remove = Ui.IconButton("Remove this device", Glyphs.Cancel, () =>
            {
                if (_settings.Current.Devices.Count == 1) { Say("Keep at least one device: without any, this PC can't tell when it has the keyboard. Use Find devices to replace it.", StatusTone.Warn); return; }
                Save(x => x.Devices.RemoveAt(index), $"Removed {d.Vid}:{d.Pid}.");
            });
            Cell(remove, i + 1, 4);
        }
        _devices.Children.Add(Ui.Inset(grid));
    }

    private async Task FindDevicesAsync()
    {
        var s = _host.Status();
        var dialog = new FindDevicesDialog(_settings, s.ThisPcName, s.OtherPcName);
        if (await dialog.ShowDialog<List<DeviceMatcher>?>(Owner) is not { Count: > 0 } found) return;
        Save(x => x.Devices = found, $"Using {found.Count} device{(found.Count == 1 ? "" : "s")}.");
        await RefreshDevicesAsync();
    }

    // ---- startup, timing, uninstall

    private async Task LoadSignInAsync(ToggleSwitch toggle, TextBlock caption)
    {
        var on = await _settings.StartsAtSignInAsync();
        if (on is null) { caption.Text = "Not installed: run the downloaded package to install."; return; }
        toggle.IsChecked = on;
        toggle.IsEnabled = true;
        toggle.IsCheckedChanged += async (_, _) =>
        {
            var want = toggle.IsChecked == true;
            var problem = await _settings.SetStartsAtSignInAsync(want);
            Say(problem ?? (want ? "Starts when you sign in." : "Won't start at sign-in. Start it from the Start menu."), problem is null ? StatusTone.Ok : StatusTone.Bad);
        };
    }

    private Control Timing(AgentOptions o)
    {
        NumericUpDown Number(int value, int min, int max, int step) =>
            new() { Value = value, Minimum = min, Maximum = max, Increment = step, FormatString = "0", Width = 140, VerticalAlignment = VerticalAlignment.Center };
        var heartbeat = Number(o.HeartbeatSeconds, 5, 300, 5);
        var poll = Number(o.PollSeconds, 1, 300, 1);
        var debounce = Number(o.DebounceMilliseconds, 0, 10000, 100);
        void Commit(object? sender, NumericUpDownValueChangedEventArgs e)
        {
            if (e.NewValue is null) return;
            var c = _settings.Current;
            var (h, p, d) = ((int)(heartbeat.Value ?? c.HeartbeatSeconds), (int)(poll.Value ?? c.PollSeconds), (int)(debounce.Value ?? c.DebounceMilliseconds));
            if (h == c.HeartbeatSeconds && p == c.PollSeconds && d == c.DebounceMilliseconds) return;
            var problem = _settings.Save(x => { x.HeartbeatSeconds = h; x.PollSeconds = p; x.DebounceMilliseconds = d; });
            Say(problem ?? "Saved. Timing applies when the agent restarts.", problem is null ? StatusTone.Info : StatusTone.Bad);
        }
        heartbeat.ValueChanged += Commit;
        poll.ValueChanged += Commit;
        debounce.ValueChanged += Commit;
        Control Line(string label, string help, NumericUpDown box, string unit) => new DockPanel
        {
            Margin = new Thickness(0, 4),
            Children =
            {
                Dock(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { box, new TextBlock { Text = unit, Width = 24, VerticalAlignment = VerticalAlignment.Center } } }, Avalonia.Controls.Dock.Right),
                new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { new TextBlock { Text = label }, Ui.Caption(help) } },
            },
        };
        var restart = Ui.Button("Restart the agent", _settings.Restart);
        var expander = new Expander
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Header = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 16,
                Children =
                {
                    Ui.GlyphText(Glyphs.Sliders, 20),
                    new StackPanel { Children = { new TextBlock { Text = "Timing" }, Ui.Caption($"Heartbeat {o.HeartbeatSeconds} s · USB poll {o.PollSeconds} s · debounce {o.DebounceMilliseconds} ms") } },
                },
            },
            Content = new StackPanel
            {
                Margin = new Thickness(36, 0, 0, 0),
                Children =
                {
                    Line("Heartbeat", "How often the agent tells the panel it's still here (5–300 s)", heartbeat, "s"),
                    Line("USB poll", "A safety net in case Windows misses a device change (1–300 s)", poll, "s"),
                    Line("Debounce", "How long the USB devices must settle before a change is reported (0–10000 ms)", debounce, "ms"),
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Margin = new Thickness(0, 8, 0, 0), Children = { restart, Ui.Caption("Timing applies when the agent restarts.") } },
                },
            },
        };
        return expander;
    }

    private static Control Dock(Control c, Avalonia.Controls.Dock d) { DockPanel.SetDock(c, d); return c; }

    private async Task UninstallAsync()
    {
        if (await new UninstallDialog().ShowDialog<bool?>(Owner) is not { } removeData) return;
        _settings.Uninstall(removeData);
    }

    private Window Owner => (Window)TopLevel.GetTopLevel(this)!;

    private static Control Row(string glyph, string title, Control caption, params Control[] right)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), MinHeight = 48 };
        var icon = Ui.GlyphText(glyph, 20);
        icon.Margin = new Thickness(0, 0, 16, 0);
        grid.Children.Add(icon);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { new TextBlock { Text = title }, caption } };
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
        foreach (var c in right)
        {
            if (c is Button b) b.Margin = new Thickness(0);
            controls.Children.Add(c);
        }
        Grid.SetColumn(controls, 2);
        grid.Children.Add(controls);
        return Ui.Card(grid);
    }
}

/// <summary>Segoe Fluent Icons code points used by Settings.</summary>
internal static class Glyphs
{
    public const string Plug = "\uE839", Key = "\uE8D7", Download = "\uE896", Pc = "\uE977", Keyboard = "\uE765", Usb = "\uE88E",
        Power = "\uE7E8", Pin = "\uE718", Sliders = "\uE9E9", Folder = "\uE8B7", Delete = "\uE74D", Cancel = "\uE711", Check = "\uE73E",
        Add = "\uE710", More = "\uE712", Grip = "\uE76F", Play = "\uE768", Undo = "\uE7A7", Apps = "\uE71D", Link = "\uE71B",
        Program = "\uE943", Up = "\uE70E", Down = "\uE70D", Copy = "\uE8C8", Record = "\uE7C8", Layers = "\uE81E", Mic = "\uE720",
        Info = "\uE946", Rename = "\uE8AC", Bell = "\uEA8F", Open = "\uE8A7";
}

/// <summary>A Fluent content dialog: title, body, buttons that name the action (agent design 08).</summary>
internal abstract class AgentDialog : Window
{
    protected readonly StackPanel Body = new() { Spacing = 12 };
    protected readonly StackPanel Footer = new() { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };

    protected AgentDialog(string title, double width = 480)
    {
        Title = title;
        Width = width;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        this.Bind(BackgroundProperty, this.GetResourceObservable("AgentLayerBrush"));
        var foot = new Border { Padding = new Thickness(24, 16), Child = Footer };
        foot.Bind(Border.BackgroundProperty, foot.GetResourceObservable("AgentMicaBrush"));
        Content = new StackPanel
        {
            Children =
            {
                new StackPanel { Margin = new Thickness(24, 20, 24, 24), Spacing = 12, Children = { new TextBlock { Text = title, FontSize = 20, FontWeight = FontWeight.SemiBold }, Body } },
                foot,
            },
        };
    }

    protected Button AddButton(string text, Action click, bool accent = false)
    {
        var b = new Button { Content = text, MinWidth = 96, HorizontalContentAlignment = HorizontalAlignment.Center };
        if (accent) b.Classes.Add("accent");
        b.Click += (_, _) => click();
        Footer.Children.Add(b);
        return b;
    }
}

/// <summary>Change the panel's address and token: checks them against the panel before saving.</summary>
internal sealed class ConnectionDialog : AgentDialog
{
    public ConnectionDialog(IAgentSettings settings, string url) : base("Panel connection")
    {
        var address = new TextBox { Text = url, PlaceholderText = "http://192.168.1.132" };
        var token = new TextBox { PasswordChar = '•', PlaceholderText = "Leave empty to keep the current token", Classes = { "revealPasswordButton" } };
        var result = Ui.Caption("");
        Body.Children.Add(new TextBlock { Text = "Address" });
        Body.Children.Add(address);
        Body.Children.Add(new TextBlock { Text = "Agent token" });
        Body.Children.Add(token);
        Body.Children.Add(Ui.Caption("Both are on the admin site's KVM page (or import the downloaded package instead). Saving restarts the agent."));
        Body.Children.Add(result);
        var current = settings.Current.Token;
        string Token() => string.IsNullOrWhiteSpace(token.Text) ? current : token.Text.Trim();
        string Url() => (address.Text ?? "").Trim().TrimEnd('/');
        var checkedOk = false;
        Button? save = null;
        async Task<bool> Check()
        {
            result.Text = "Checking…";
            var r = await settings.CheckConnectionAsync(Url(), Token());
            result.Text = r.Message;
            result.Foreground = new SolidColorBrush(Ui.ToneColor(r.Ok ? StatusTone.Ok : StatusTone.Bad));
            result.Opacity = 1;
            return r.Ok;
        }
        address.TextChanged += (_, _) => { checkedOk = false; if (save is not null) save.Content = "Save and reconnect"; };
        token.TextChanged += (_, _) => { checkedOk = false; if (save is not null) save.Content = "Save and reconnect"; };
        AddButton("Check", () => _ = Check());
        AddButton("Cancel", () => Close(null));
        save = AddButton("Save and reconnect", async () =>
        {
            if (!checkedOk && (string)save!.Content! != "Save anyway")
            {
                checkedOk = await Check();
                if (!checkedOk) { save.Content = "Save anyway"; return; }
            }
            Close(((string Url, string Token)?)(Url(), string.IsNullOrWhiteSpace(token.Text) ? "" : token.Text.Trim()));
        }, accent: true);
    }
}

/// <summary>
/// Record the switch hotkey (agent design 08 § A, single chord): a low-level keyboard hook sees every key, Win
/// included, and keeps them from Windows while the dialog is open, so Win doesn't open Start and Win+letter
/// shortcuts don't fire. The agent's own hotkey is let go meanwhile.
/// </summary>
internal sealed class HotkeyRecorderDialog : AgentDialog
{
    private readonly IAgentSettings _settings;
    private readonly KeyboardHook _hook = new();
    private readonly ContentControl _keys = new() { HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _hint = Ui.Caption("");
    private readonly Button _use;
    private string? _recorded;

    public HotkeyRecorderDialog(IAgentSettings settings) : base("Switch hotkey")
    {
        _settings = settings;
        var zone = new Border
        {
            BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(8), Padding = new Thickness(16, 28),
            Child = new StackPanel { Spacing = 12, Children = { _keys, _hint } },
        };
        zone.Bind(Border.BorderBrushProperty, zone.GetResourceObservable("AgentAccentBrush"));
        _hint.HorizontalAlignment = HorizontalAlignment.Center;
        Body.Children.Add(zone);
        Body.Children.Add(Ui.Caption("Every key goes to this box while it's open; use the buttons to finish."));
        AddButton("Clear", () => Show(null, ""));
        AddButton("Cancel", () => Close(null));
        _use = AddButton("Use these keys", () => Close(_recorded), accent: true);
        Show(null, "");
        _hook.Chord += OnChord;
        Opened += (_, _) => { _settings.PauseHotkey(true); _hook.Start(); };
        Closed += (_, _) => { _hook.Dispose(); _settings.PauseHotkey(false); };
    }

    private void OnChord(string? chord, string live)
    {
        if (chord is null) { if (_recorded is null) Show(null, live); return; }
        Show(chord, chord);
    }

    private void Show(string? chord, string live)
    {
        _recorded = null;
        if (live.Length == 0)
        {
            _keys.Content = new TextBlock { Text = "Press the keys…", FontSize = 20, Opacity = 0.7 };
            _hint.Text = $"e.g. {HotkeyText.Default} (the default)";
        }
        else _keys.Content = Ui.KeyChips(live);
        if (chord is not null)
        {
            var problem = HotkeyText.Problem(chord);
            _hint.Text = problem ?? "Press again to change, or use these keys.";
            if (problem is null) _recorded = chord;
        }
        _use.IsEnabled = _recorded is not null;
    }
}

/// <summary>WH_KEYBOARD_LL for the recorder: reports the chord being held and swallows the keys.</summary>
internal sealed class KeyboardHook : IDisposable
{
    private const int WH_KEYBOARD_LL = 13, WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105;
    private readonly HookProc _proc;
    private readonly HashSet<int> _down = [];
    private nint _hook;

    /// <summary>(chord when a non-modifier key went down, else null; the live text of what's held).</summary>
    public event Action<string?, string>? Chord;

    public KeyboardHook() => _proc = Proc;

    public void Start()
    {
        if (_hook == 0) _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(null), 0);
    }

    private nint Proc(int code, nint wParam, nint lParam)
    {
        if (code < 0) return CallNextHookEx(_hook, code, wParam, lParam);
        var vk = Marshal.ReadInt32(lParam);
        var msg = (int)wParam;
        if (msg is WM_KEYDOWN or WM_SYSKEYDOWN)
        {
            _down.Add(vk);
            bool ctrl = Has(0x11, 0xA2, 0xA3), alt = Has(0x12, 0xA4, 0xA5), shift = Has(0x10, 0xA0, 0xA1), win = Has(0x5B, 0x5C);
            var name = ((System.Windows.Forms.Keys)vk).ToString();
            var chord = HotkeyText.From(ctrl, alt, shift, win, name);
            var live = string.Join('+', new[] { ctrl ? "Ctrl" : null, alt ? "Alt" : null, shift ? "Shift" : null, win ? "Win" : null }.Where(s => s is not null)) + (chord is null ? "+…" : "");
            Dispatcher.UIThread.Post(() => Chord?.Invoke(chord, chord ?? (live == "+…" ? "" : live)));
        }
        else if (msg is WM_KEYUP or WM_SYSKEYUP) _down.Remove(vk);
        return 1; // swallowed: nothing else sees keys while recording
    }

    private bool Has(params int[] vks) => vks.Any(_down.Contains);

    public void Dispose()
    {
        if (_hook != 0) UnhookWindowsHookEx(_hook);
        _hook = 0;
    }

    private delegate nint HookProc(int code, nint wParam, nint lParam);
    [DllImport("user32.dll", SetLastError = true)] private static extern nint SetWindowsHookEx(int id, HookProc proc, nint module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hook, int code, nint wParam, nint lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? name);
}

/// <summary>Find KVM devices (agent design 08 § D): switch away and back; whatever moved is the KVM.</summary>
internal sealed class FindDevicesDialog : AgentDialog
{
    private readonly IAgentSettings _settings;
    private readonly string _thisPc, _otherPc;
    private readonly StackPanel _steps = new() { Spacing = 10 };
    private readonly StackPanel _found = new() { Spacing = 4 };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly Button _use;
    private readonly List<(CheckBox Use, ComboBox Role, UsbDevice Device)> _rows = [];
    private DeviceDiscovery? _discovery;
    private bool _busy;

    public FindDevicesDialog(IAgentSettings settings, string thisPc, string otherPc) : base("Find KVM devices", 600)
    {
        _settings = settings;
        _thisPc = thisPc;
        _otherPc = otherPc;
        Body.Children.Add(_steps);
        Body.Children.Add(_found);
        AddButton("Start over", () => _ = StartAsync());
        AddButton("Cancel", () => Close(null));
        _use = AddButton("Use these devices", Use, accent: true);
        _timer.Tick += async (_, _) => await TickAsync();
        Opened += async (_, _) => await StartAsync();
        Closed += (_, _) => _timer.Stop();
    }

    private async Task StartAsync()
    {
        _timer.Stop();
        _discovery = null;
        _rows.Clear();
        _found.Children.Clear();
        _use.IsEnabled = false;
        _use.Content = "Use these devices";
        ShowSteps(DiscoveryStage.SwitchAway, "Looking at this PC's USB devices…");
        _discovery = new DeviceDiscovery(await _settings.UsbDevicesAsync());
        ShowSteps(DiscoveryStage.SwitchAway, null);
        _timer.Start();
    }

    private async Task TickAsync()
    {
        if (_busy || _discovery is null) return;
        _busy = true;
        try
        {
            var stage = _discovery.Feed(await _settings.UsbDevicesAsync(), DateTimeOffset.Now);
            ShowSteps(stage, null);
            if (stage is DiscoveryStage.Done or DiscoveryStage.NothingMoved) { _timer.Stop(); ShowFound(); }
        }
        finally { _busy = false; }
    }

    private void ShowSteps(DiscoveryStage stage, string? note)
    {
        _steps.Children.Clear();
        var first = stage is DiscoveryStage.SwitchAway or DiscoveryStage.SettlingAway;
        var done = stage is DiscoveryStage.Done or DiscoveryStage.NothingMoved;
        _steps.Children.Add(Step(1, $"Switch the KVM to {_otherPc} now: press its button, or tap {_otherPc} on the panel. This PC's keyboard and mouse go with it; that's expected.",
            first ? (stage == DiscoveryStage.SettlingAway ? "Devices changed; waiting for them to settle…" : "Waiting for the USB devices to change…") : null, !first, first));
        _steps.Children.Add(Step(2, $"Now switch back to {_thisPc}.",
            stage == DiscoveryStage.SwitchBack ? "Waiting for them to come back…" : stage == DiscoveryStage.SettlingBack ? "They're back; waiting for them to settle…" : null, done, !first && !done));
        if (note is not null) _steps.Children.Add(Ui.Caption(note));
    }

    private static Control Step(int n, string text, string? status, bool done, bool current)
    {
        var dot = new Border
        {
            Width = 24, Height = 24, CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(2), VerticalAlignment = VerticalAlignment.Top,
            Child = done ? Ui.GlyphText(Glyphs.Check, 12) : new TextBlock { Text = n.ToString(), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        dot.Bind(Border.BorderBrushProperty, dot.GetResourceObservable("AgentAccentBrush"));
        if (done)
        {
            dot.Bind(Border.BackgroundProperty, dot.GetResourceObservable("AgentAccentBrush"));
            dot.Bind(TextElement.ForegroundProperty, dot.GetResourceObservable("AgentOnAccentBrush"));
        }
        if (dot.Child is Control c) { c.HorizontalAlignment = HorizontalAlignment.Center; c.VerticalAlignment = VerticalAlignment.Center; }
        var words = new StackPanel { Spacing = 2, Opacity = current || done ? 1 : 0.6, Children = { new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap } } };
        if (status is not null) words.Children.Add(Ui.Caption(status));
        var row = new DockPanel { Children = { dot, words } };
        DockPanel.SetDock(dot, Avalonia.Controls.Dock.Left);
        words.Margin = new Thickness(12, 2, 0, 0);
        return row;
    }

    private void ShowFound()
    {
        _found.Children.Clear();
        _rows.Clear();
        if (_discovery is not { Stage: DiscoveryStage.Done } d)
        {
            _found.Children.Add(Ui.Inset(Ui.Caption("Nothing left and came back. Check that the KVM switched (the panel shows which PC has it), then Start over.")));
            return;
        }
        var list = new StackPanel { Spacing = 4, Children = { Ui.Caption("Devices that left and came back") } };
        foreach (var (device, role) in d.Moved)
        {
            var use = new CheckBox { IsChecked = true, VerticalAlignment = VerticalAlignment.Center };
            var pick = new ComboBox { ItemsSource = DeviceRoles.All.Select(r => r.Label).ToList(), SelectedItem = DeviceRoles.Label(role), Width = 180, FontSize = 12 };
            var name = new TextBlock { Text = $"{device.Name}  {device.VidPid}", VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            var line = new DockPanel { Children = { use, pick, name } };
            DockPanel.SetDock(use, Avalonia.Controls.Dock.Left);
            DockPanel.SetDock(pick, Avalonia.Controls.Dock.Right);
            use.IsCheckedChanged += (_, _) => UpdateUse();
            list.Children.Add(line);
            _rows.Add((use, pick, device));
        }
        _found.Children.Add(Ui.Inset(list));
        _found.Children.Add(Ui.Caption("A hub counts as keyboard and mouse. These replace the current list."));
        UpdateUse();
    }

    private void UpdateUse()
    {
        var n = _rows.Count(r => r.Use.IsChecked == true);
        _use.IsEnabled = n > 0;
        _use.Content = n == 1 ? "Use 1 device" : $"Use {n} devices";
    }

    private void Use() => Close(_rows.Where(r => r.Use.IsChecked == true).Select(r => new DeviceMatcher
    {
        Role = DeviceRoles.All.FirstOrDefault(x => x.Label == r.Role.SelectedItem as string).Role ?? "Hub",
        Vid = r.Device.Vid,
        Pid = r.Device.Pid,
    }).ToList());
}

/// <summary>"Save changes to Launchers?" when leaving a page or closing with unsaved changes (agent design 08 § D).</summary>
internal sealed class UnsavedDialog : AgentDialog
{
    public UnsavedDialog(string what, string summary) : base($"Save changes to {what}?", 440)
    {
        Body.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Text = $"You changed: {(summary.Length > 0 ? summary : "something")}. If you leave without saving, the changes are lost.",
        });
        AddButton("Save", () => Close("save"), accent: true);
        AddButton("Don't save", () => Close("discard"));
        AddButton("Cancel", () => Close(null));
    }
}

/// <summary>Uninstall, with the choice to keep or remove the launchers, panels and settings.</summary>
internal sealed class UninstallDialog : AgentDialog
{
    /// <summary>Remove the data too (true), keep it (false), or cancelled (null): for the standalone dialog from "Installed apps".</summary>
    public bool? Choice { get; private set; }

    public UninstallDialog() : base("Uninstall the agent?", 460)
    {
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var data = new CheckBox { Content = "Also remove my settings, launchers and panels" };
        Body.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Text = "The agent stops, its sign-in task and Start menu entry are removed, and its program folder is deleted. The panel stops hearing from this PC.",
        });
        Body.Children.Add(data);
        Body.Children.Add(Ui.Caption("Claude Code's settings are put back as they were."));
        AddButton("Cancel", () => Close(null));
        var go = AddButton("Uninstall", () => { Choice = data.IsChecked == true; Close((bool?)Choice); });
        Ui.Danger(go);
    }
}
