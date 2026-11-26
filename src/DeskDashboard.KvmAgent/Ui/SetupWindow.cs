using System.Diagnostics;
using System.IO.Compression;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using DeskDashboard.KvmAgent.Settings;
// WinForms (still referenced until 8.10) brings a global using System.Windows.Forms; these names mean Avalonia's here.
using Application = Avalonia.Application;
using Button = Avalonia.Controls.Button;
using Control = Avalonia.Controls.Control;
using HorizontalAlignment = Avalonia.Layout.HorizontalAlignment;
using Orientation = Avalonia.Layout.Orientation;
using Brushes = Avalonia.Media.Brushes;
using ProgressBar = Avalonia.Controls.ProgressBar;

namespace DeskDashboard.KvmAgent.Ui;

public enum SetupMode { Install, Uninstall }

/// <summary>The setup wizard and the uninstall dialog as their own small app (no tray): the package's exe, "Installed apps".</summary>
public sealed class SetupApp(SetupMode mode, string? config, string? snapshot = null) : Application
{
    public int ExitCode { get; private set; } = 1;

    public override void Initialize() => AgentApp.ApplyTheme(this, PortAccent(config));

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
            if (mode == SetupMode.Install)
            {
                var wizard = new SetupWindow(config);
                wizard.Closed += (_, _) => ExitCode = wizard.Installed ? 0 : 1;
                desktop.MainWindow = wizard;
                if (snapshot is not null) // development: the Welcome page as a PNG, then close (nothing is installed)
                    DispatcherTimer.RunOnce(() =>
                    {
                        using var bitmap = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize((int)wizard.Bounds.Width, (int)wizard.Bounds.Height), new Vector(96, 96));
                        bitmap.Render(wizard);
                        bitmap.Save(snapshot, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                        wizard.Close();
                    }, TimeSpan.FromSeconds(3));
            }
            else
            {
                var dialog = new UninstallDialog();
                dialog.Closed += (_, _) =>
                {
                    if (dialog.Choice is not { } removeData) return;
                    foreach (var step in Installer.Uninstall(removeData)) Trace.WriteLine(step);
                    ExitCode = 0;
                };
                desktop.MainWindow = dialog;
            }
        }
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>This PC's colour from the package (work is port 2, amber), before anything is installed.</summary>
    private static string PortAccent(string? config) =>
        config is not null && AgentOptions.Load(config).Options?.MachineId.Equals("work", StringComparison.OrdinalIgnoreCase) == true ? "#FFB74D" : "#4FC3F7";

    public static int Run(SetupMode mode, string? config, string? snapshot = null)
    {
        SetupApp? app = null;
        AppBuilder.Configure(() => app = new SetupApp(mode, config, snapshot)).UsePlatformDetect().LogToTrace().StartWithClassicDesktopLifetime([]);
        return app?.ExitCode ?? 1;
    }
}

/// <summary>
/// Set up DeskDashboard Agent (agent design 07, Phase 8.8): Welcome (this PC and the panel from the package, checked
/// first), Install (each step ticks off live, then a test report and the KVM devices), Done (the tray and the hotkey).
/// Problems say what to check; without a package it says how to get one.
/// </summary>
internal sealed class SetupWindow : Window
{
    private readonly ContentControl _body = new();
    private readonly StackPanel _footer = new() { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
    private string? _config;
    private AgentOptions? _options;
    private readonly List<(string Text, string? Sub, string State)> _steps = [];
    private (bool Ok, string Text, TimeSpan Took)? _report;
    private Presence? _presence;

    public bool Installed { get; private set; }

    public SetupWindow(string? config)
    {
        Title = "Set up DeskDashboard Agent";
        Width = 580;
        Height = 560;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        this.Bind(BackgroundProperty, this.GetResourceObservable("AgentLayerBrush"));
        var foot = new Border { Padding = new Thickness(28, 16), BorderThickness = new Thickness(0, 1, 0, 0), Child = _footer };
        foot.Bind(Border.BackgroundProperty, foot.GetResourceObservable("AgentCardBrush"));
        foot.Bind(Border.BorderBrushProperty, foot.GetResourceObservable("AgentStrokeBrush"));
        var dock = new DockPanel();
        DockPanel.SetDock(foot, Avalonia.Controls.Dock.Bottom);
        dock.Children.Add(foot);
        dock.Children.Add(new ScrollViewer { Content = new Border { Padding = new Thickness(28, 24), Child = _body } });
        Content = dock;
        Use(config);
    }

    private void Use(string? config)
    {
        _config = config;
        _options = config is null ? null : AgentOptions.Load(config).Options;
        if (_options is null || string.IsNullOrWhiteSpace(_options.Token)) NoSettings(config is null ? null : "That file doesn't have this PC's address and token.");
        else Welcome();
    }

    private string PcName => _options is { } o && o.DisplayName.Length > 0 ? o.DisplayName : _options?.MachineId ?? "This PC";

    // ---- steps header

    private static Control Steps(int current)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 0, 20) };
        string[] names = ["Welcome", "Install", "Done"];
        for (var i = 0; i < names.Length; i++)
        {
            var dot = new Border
            {
                Width = 20, Height = 20, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(i < current ? 0 : i == current ? 2 : 1),
                Child = new TextBlock { Text = i < current ? "✓" : (i + 1).ToString(), FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            if (i < current)
            {
                dot.Bind(Border.BackgroundProperty, dot.GetResourceObservable("AgentAccentBrush"));
                dot.Child.Bind(TextBlock.ForegroundProperty, dot.GetResourceObservable("AgentOnAccentBrush"));
            }
            else dot.Bind(Border.BorderBrushProperty, dot.GetResourceObservable(i == current ? "AgentAccentBrush" : "AgentStrokeBrush"));
            row.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 6, Opacity = i <= current ? 1 : 0.55,
                Children = { dot, new TextBlock { Text = names[i], FontSize = 12, FontWeight = i == current ? FontWeight.SemiBold : FontWeight.Normal, VerticalAlignment = VerticalAlignment.Center } },
            });
            if (i < names.Length - 1) row.Children.Add(new TextBlock { Text = "—", Opacity = 0.4, VerticalAlignment = VerticalAlignment.Center });
        }
        return row;
    }

    private static TextBlock Heading(string text) => new() { Text = text, FontSize = 20, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 12), TextWrapping = TextWrapping.Wrap };

    private void Buttons(params Button[] buttons)
    {
        _footer.Children.Clear();
        foreach (var b in buttons) { b.MinWidth = 96; b.HorizontalContentAlignment = HorizontalAlignment.Center; _footer.Children.Add(b); }
    }

    private static Button B(string text, Action click, bool accent = false)
    {
        var b = new Button { Content = text };
        if (accent) b.Classes.Add("accent");
        b.Click += (_, _) => click();
        return b;
    }

    private static Control Row(string glyph, string title, string sub, Control right) => Row(glyph, title, Ui.Caption(sub), right);

    private static Control Row(string glyph, string title, TextBlock sub, Control right)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), MinHeight = 56 };
        var icon = Ui.GlyphText(glyph, 20);
        icon.Margin = new Thickness(0, 0, 14, 0);
        grid.Children.Add(icon);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { new TextBlock { Text = title }, sub } };
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        right.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(right, 2);
        grid.Children.Add(right);
        var card = Ui.Card(grid);
        card.Margin = new Thickness(0, 0, 0, 4);
        return card;
    }

    // ---- 1 · Welcome

    private void Welcome()
    {
        var o = _options!;
        var icon = new Border
        {
            Width = 56, Height = 56, CornerRadius = new CornerRadius(12),
            Child = new TextBlock { Text = Glyphs.Pc, FontFamily = Ui.Glyph.Font, FontSize = 28, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        icon.Bind(Border.BackgroundProperty, icon.GetResourceObservable("AgentAccentBrush"));
        icon.Child.Bind(TextBlock.ForegroundProperty, icon.GetResourceObservable("AgentOnAccentBrush"));
        var pill = Ui.Pill("Checking…", StatusTone.Neutral);
        var host = Uri.TryCreate(o.DashboardUrl, UriKind.Absolute, out var u) ? u.Host : o.DashboardUrl;
        var panelSub = Ui.Caption("Checking it can be reached…");
        var update = File.Exists(Installer.InstalledExe);
        _body.Content = new StackPanel
        {
            Children =
            {
                Steps(0),
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 16, Margin = new Thickness(0, 0, 0, 16),
                    Children =
                    {
                        icon,
                        new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { new TextBlock { Text = update ? "Update the agent on this PC" : "Connect this PC to the panel", FontSize = 20, FontWeight = FontWeight.SemiBold }, Ui.Caption($"For {Environment.UserName} · no admin rights needed") } },
                    },
                },
                Row(Glyphs.Pc, "This PC on the panel", "From the package you downloaded", new TextBlock { Text = PcName, FontWeight = FontWeight.SemiBold }),
                Row(Glyphs.Plug, "Panel", panelSub, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new TextBlock { Text = host, Opacity = 0.75, VerticalAlignment = VerticalAlignment.Center }, pill } }),
                new TextBlock
                {
                    Margin = new Thickness(0, 16, 0, 0), FontSize = 12, Opacity = 0.75, TextWrapping = TextWrapping.Wrap,
                    Text = "The agent tells the panel which PC has the keyboard, and runs the buttons you set up. It starts when you sign in. An installed agent is updated in place, keeping your launchers, panels and settings.",
                },
            },
        };
        Buttons(B("Cancel", Close), B(update ? "Update" : "Install", () => _ = InstallAsync(), accent: true));
        _ = CheckAsync();

        async Task CheckAsync()
        {
            var r = await AgentSettingsController.Check(o.DashboardUrl, o.Token);
            Ui.SetPill(pill, r.Ok ? "Found" : "Not reached", r.Ok ? StatusTone.Ok : StatusTone.Warn);
            panelSub.Text = r.Ok ? "Reachable now" : $"{r.Message} You can install anyway; the agent keeps trying.";
        }
    }

    // ---- 2 · Install

    private async Task InstallAsync()
    {
        _steps.Clear();
        _report = null;
        _presence = null;
        ShowInstalling("Installing…", running: "Copying the agent");
        Buttons(B("Back", () => { }), B("Next", () => { }, accent: true));
        foreach (var b in _footer.Children.OfType<Button>()) b.IsEnabled = false;
        try
        {
            // Already installed for this PC: keep its settings (hotkey, devices, timing edited in Settings) and take only the
            // address and token from the package; the package's own settings are for a first install.
            var installed = AgentOptions.Load(Installer.InstalledConfig).Options;
            var keep = installed is not null && _options is not null && installed.MachineId.Equals(_options.MachineId, StringComparison.OrdinalIgnoreCase);
            void Step(string s) => Dispatcher.UIThread.Post(() =>
            {
                _steps.Add((Short(s), Where(s), "ok"));
                ShowInstalling("Installing…", running: "Sending a test report to the panel…");
            });
            await Task.Run(() =>
            {
                Installer.Install(_config, keepConfig: keep, step: Step);
                if (!keep || _options is null) return;
                var (_, problems) = AgentSettingsFile.Update(Installer.InstalledConfig, o => { o.DashboardUrl = _options.DashboardUrl; o.Token = _options.Token; });
                Step(problems.Count == 0 ? "Kept this PC's settings (the package's address and token)" : $"Kept this PC's settings ({string.Join(" ", problems)})");
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            _steps.Add(("The install didn't finish", ex.Message, "bad"));
            ShowInstalling("Something went wrong", running: null);
            Buttons(B("Close", Close), B("Try again", () => _ = InstallAsync(), accent: true));
            return;
        }
        Installed = true;
        await TestAsync();
        Installer.StartInstalled();
    }

    private async Task TestAsync()
    {
        ShowInstalling("Installing…", running: "Sending a test report to the panel…");
        _report = await Task.Run(Program.TestReportResult);
        _steps.RemoveAll(s => s.Text.StartsWith("The test report", StringComparison.Ordinal) || s.Text.StartsWith("Sent a test report", StringComparison.Ordinal) || s.Text.StartsWith("The KVM", StringComparison.Ordinal));
        _steps.Add(_report.Value.Ok ? ($"Sent a test report: it arrived in {_report.Value.Took.TotalMilliseconds:0} ms", null, "ok")
            : ("The test report didn't reach the panel", $"{_report.Value.Text}. The agent keeps trying in the background.", "bad"));
        ShowInstalling("Installing…", running: "Checking the KVM devices…");
        if (AgentOptions.Load(Installer.InstalledConfig).Options is { } o)
        {
            try { _presence = await new WmiPresenceDetector(() => o.Devices).DetectAsync(CancellationToken.None); }
            catch (Exception ex) when (ex is System.Management.ManagementException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException) { }
        }
        _steps.Add(_presence switch
        {
            { Any: true } => ("The KVM's devices are here: this PC has the keyboard", null, "ok"),
            not null => ("The KVM's devices aren't here now", "That's fine while the other PC has the keyboard. If this PC has it, use Settings › KVM devices › Find devices.", "info"),
            _ => ("Couldn't look at the USB devices", null, "info"),
        });
        if (_report.Value.Ok) { Done(); return; }
        ShowInstalling("Installed, with one problem", running: null, hint: "Check the panel is on, and that this PC's network is set to Private in Windows (Settings › Network › Properties).");
        Buttons(B("Finish anyway", Done), B("Try again", () => _ = TestAsync(), accent: true));
    }

    /// <summary>"Copied the agent to C:\…" → ("Copied the agent", "C:\…").</summary>
    private static string Short(string step) => step.Split(" to ", 2)[0].Split(" (", 2)[0];
    private static string? Where(string step) => step.Contains(" to ") ? step.Split(" to ", 2)[1] : step.Contains(" (") ? step.Split(" (", 2)[1].TrimEnd(')') : null;

    private void ShowInstalling(string title, string? running, string? hint = null)
    {
        var list = new StackPanel { Spacing = 2 };
        foreach (var (text, sub, state) in _steps) list.Children.Add(Check(state, text, sub));
        if (running is not null) list.Children.Add(Check("run", running, null));
        var panel = new StackPanel { Children = { Steps(1), Heading(title), list } };
        if (hint is not null)
        {
            var color = Ui.ToneColor(StatusTone.Warn);
            panel.Children.Add(new Border
            {
                Margin = new Thickness(0, 12, 0, 0), Padding = new Thickness(12, 8), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1),
                Background = new SolidColorBrush(color, 0.12), BorderBrush = new SolidColorBrush(color, 0.45),
                Child = new TextBlock { Text = hint, FontSize = 12, TextWrapping = TextWrapping.Wrap },
            });
        }
        _body.Content = panel;
    }

    private static Control Check(string state, string text, string? sub)
    {
        var tone = state switch { "ok" => StatusTone.Ok, "bad" => StatusTone.Bad, "info" => StatusTone.Info, _ => StatusTone.Neutral };
        Control mark = state == "run"
            ? new ProgressBar { IsIndeterminate = true, Width = 16, MinWidth = 16, Height = 4, VerticalAlignment = VerticalAlignment.Center }
            : new TextBlock { Text = state switch { "ok" => Glyphs.Check, "bad" => "\uE7BA", _ => Glyphs.Info }, FontFamily = Ui.Glyph.Font, FontSize = 14, Foreground = new SolidColorBrush(Ui.ToneColor(tone)) };
        mark.Width = 20;
        mark.Margin = new Thickness(0, 2, 10, 0);
        mark.VerticalAlignment = VerticalAlignment.Top;
        var words = new StackPanel { Children = { new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Opacity = state == "run" ? 0.8 : 1 } } };
        if (sub is not null) words.Children.Add(Ui.Caption(sub));
        var row = new DockPanel { Margin = new Thickness(0, 5) };
        DockPanel.SetDock(mark, Avalonia.Controls.Dock.Left);
        row.Children.Add(mark);
        row.Children.Add(words);
        return row;
    }

    // ---- 3 · Done

    private void Done()
    {
        var hotkey = AgentOptions.Load(Installer.InstalledConfig).Options?.ToggleHotkey ?? HotkeyText.Default;
        var badge = new Border
        {
            Width = 56, Height = 56, CornerRadius = new CornerRadius(28), HorizontalAlignment = HorizontalAlignment.Center,
            Background = new SolidColorBrush(Ui.ToneColor(StatusTone.Ok), 0.18),
            Child = new TextBlock { Text = Glyphs.Check, FontFamily = Ui.Glyph.Font, FontSize = 26, Foreground = new SolidColorBrush(Ui.ToneColor(StatusTone.Ok)), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        var reached = _report is { Ok: true } r ? $"The test report arrived in {r.Took.TotalMilliseconds:0} ms" : "The panel wasn't reached yet; the agent keeps trying";
        var keyboard = _presence is { Any: true } ? ", and the KVM's devices are here, so this PC has the keyboard." : ".";
        _body.Content = new StackPanel
        {
            Children =
            {
                Steps(2),
                badge,
                new TextBlock { Text = _report is { Ok: true } ? $"{PcName} is on the panel" : $"{PcName} is installed", FontSize = 20, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 4) },
                new TextBlock { Text = reached + keyboard, FontSize = 12, Opacity = 0.75, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 0, 0, 20) },
                Row(Glyphs.Pin, "Find it in the tray", "It may be under the ^ arrow. Click it for status, double-click for the window.", new Border()),
                Row(Glyphs.Keyboard, "Switch from the keyboard", "From either PC", Ui.KeyChips(hotkey)),
            },
        };
        Buttons(B("Close", Close), B("Set up launchers", () => { OpenAgent("launchers"); Close(); }, accent: true));
    }

    /// <summary>Opens the installed agent's window on a page (it may still be starting: a second launch hands the page over).</summary>
    private static void OpenAgent(string page)
    {
        try { Process.Start(new ProcessStartInfo(Installer.InstalledExe) { ArgumentList = { "run", "--open", page }, UseShellExecute = false })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception) { }
    }

    // ---- no package

    private void NoSettings(string? problem)
    {
        var color = Ui.ToneColor(StatusTone.Bad);
        var steps = new StackPanel { Spacing = 6, Margin = new Thickness(0, 4, 0, 12) };
        string[] lines =
        [
            "Open the panel's admin site (long-press the clock on the panel for its address).",
            "On the KVM page, choose Download agent for this PC.",
            "Run the downloaded KvmAgent.exe, or choose its settings below.",
        ];
        for (var i = 0; i < lines.Length; i++) steps.Children.Add(new TextBlock { Text = $"{i + 1}. {lines[i]}", TextWrapping = TextWrapping.Wrap, FontSize = 13, Opacity = 0.85 });
        var choose = Ui.Button("I have the settings file…", ChooseAsync);
        choose.Content = Ui.IconLabel(Glyphs.Download, "I have the settings file…");
        choose.HorizontalAlignment = HorizontalAlignment.Left;
        _body.Content = new StackPanel
        {
            Children =
            {
                Steps(0),
                new Border
                {
                    Padding = new Thickness(14, 10), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 0, 16),
                    Background = new SolidColorBrush(color, 0.12), BorderBrush = new SolidColorBrush(color, 0.45),
                    Child = new StackPanel { Children = { new TextBlock { Text = "No settings found", FontWeight = FontWeight.SemiBold }, new TextBlock { Text = problem ?? "This copy of the agent didn't come with this PC's settings.", FontSize = 12, TextWrapping = TextWrapping.Wrap } } },
                },
                steps,
                choose,
            },
        };
        Buttons(B("Close", Close));
    }

    private async Task ChooseAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose this PC's agent package or settings", AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Agent package (.zip or appsettings.json)") { Patterns = ["*.zip", "*.json"] }],
        });
        if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path) return;
        if (path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            // The package's settings, copied out of the zip to a temp file the installer copies from.
            try
            {
                using var zip = ZipFile.OpenRead(path);
                var entry = zip.Entries.FirstOrDefault(e => e.Name.EndsWith("appsettings.json", StringComparison.OrdinalIgnoreCase));
                if (entry is null) { NoSettings("That zip has no appsettings.json: download this PC's package from the admin site."); return; }
                var temp = Path.Combine(Path.GetTempPath(), $"DeskDashboard-setup-{Guid.NewGuid():N}.json");
                entry.ExtractToFile(temp);
                path = temp;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException) { NoSettings($"That zip can't be read: {ex.Message}"); return; }
        }
        Use(path);
    }
}
