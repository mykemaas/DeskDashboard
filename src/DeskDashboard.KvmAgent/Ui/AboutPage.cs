using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using DeskDashboard.KvmAgent.Diagnostics;
using DeskDashboard.KvmAgent.Updates;
// WinForms (still referenced until 8.10) brings a global using System.Windows.Forms; these names mean Avalonia's here.
using Button = Avalonia.Controls.Button;
using Control = Avalonia.Controls.Control;
using HorizontalAlignment = Avalonia.Layout.HorizontalAlignment;
using Orientation = Avalonia.Layout.Orientation;
using TextBox = Avalonia.Controls.TextBox;
using UserControl = Avalonia.Controls.UserControl;
using Brushes = Avalonia.Media.Brushes;
using FontFamily = Avalonia.Media.FontFamily;

namespace DeskDashboard.KvmAgent.Ui;

/// <summary>
/// About &amp; logs (agent design 06 § B, Phase 8.7): the version and where it lives, Copy diagnostics for bug reports,
/// the update offer with Update now or Check now, and today's log in the window, newest first, filtered, searched and live.
/// </summary>
internal sealed class AboutPage : UserControl
{
    private static readonly FontFamily Mono = new("Cascadia Mono, Consolas, monospace");
    private readonly IAgentUiHost _host;
    private readonly ContentControl _update = new();
    private readonly StackPanel _lines = new();
    private readonly TextBox _search = new() { PlaceholderText = "Search", Width = 220 };
    private readonly TextBlock _footer = Ui.Caption("");
    private readonly TextBlock _copied = Ui.Caption("");
    private readonly DispatcherTimer _live = new() { Interval = TimeSpan.FromSeconds(2) };
    private LogLevelShown _level = LogLevelShown.All;
    private int _shownCount = -1;
    private DateTime _shownLast;

    public AboutPage(IAgentUiHost host)
    {
        _host = host;
        var icon = new Border
        {
            Width = 48, Height = 48, CornerRadius = new CornerRadius(10),
            Child = new TextBlock { Text = Glyphs.Pc, FontFamily = Ui.Glyph.Font, FontSize = 24, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        icon.Bind(Border.BackgroundProperty, icon.GetResourceObservable("AgentAccentBrush"));
        if (icon.Child is TextBlock glyph) glyph.Bind(TextBlock.ForegroundProperty, glyph.GetResourceObservable("AgentOnAccentBrush"));
        var built = AgentCore.BuildTime is { } b ? $" · built {b.ToLocalTime():g}" : "";
        var copy = Ui.Button("Copy diagnostics", CopyDiagnosticsAsync);
        copy.Content = Ui.IconLabel(Glyphs.Copy, "Copy diagnostics");
        var folder = Ui.Button("Open config folder", host.OpenConfigFolder);
        folder.Content = Ui.IconLabel(Glyphs.Folder, "Open config folder");
        foreach (var x in new[] { copy, folder }) x.Margin = new Thickness(0);
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        head.Children.Add(icon);
        var words = new StackPanel
        {
            Margin = new Thickness(16, 0), VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = "DeskDashboard Agent", FontSize = 16, FontWeight = FontWeight.SemiBold },
                Ui.Caption($"Version {AgentCore.Version}{built} · {(Installer.IsInstalledCopy ? $"installed in {Installer.InstallDir}" : $"running from {AppContext.BaseDirectory} (not the installed copy)")}"),
                _copied,
            },
        };
        Grid.SetColumn(words, 1);
        head.Children.Add(words);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Children = { copy, folder } };
        Grid.SetColumn(buttons, 2);
        head.Children.Add(buttons);

        var levels = PanelsPage.Segmented([("All", "All"), ("Warnings", "Warnings"), ("Errors", "Errors")], "All", v => { _level = Enum.Parse<LogLevelShown>(v); Refresh(force: true); });
        var open = Ui.Button("Open file", () => OpenFile());
        open.Content = Ui.IconLabel(Glyphs.Open, "Open file");
        open.Margin = new Thickness(0);
        var bar = new DockPanel { Margin = new Thickness(0, 20, 0, 8) };
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { levels, _search, open } };
        DockPanel.SetDock(tools, Avalonia.Controls.Dock.Right);
        bar.Children.Add(tools);
        bar.Children.Add(new TextBlock { Text = "Log", FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        _search.TextChanged += (_, _) => Refresh(force: true);
        var logCard = Ui.Card(_lines);
        logCard.Padding = new Thickness(0, 8);

        Content = new StackPanel
        {
            Children =
            {
                new TextBlock { Text = "About & logs", FontSize = 28, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 12) },
                Ui.Card(head),
                _update,
                bar,
                logCard,
                _footer,
            },
        };
        _live.Tick += (_, _) => { Refresh(force: false); ShowUpdate(); };
        if (host.Update is { } update) update.Changed += (_, _) => Dispatcher.UIThread.Post(ShowUpdate);
        AttachedToVisualTree += (_, _) => { Refresh(force: true); ShowUpdate(); _live.Start(); };
        DetachedFromVisualTree += (_, _) => _live.Stop();
    }

    // ---- update

    private bool _later;

    private void ShowUpdate()
    {
        if (_host.Update is not { } update) { _update.Content = null; return; }
        var s = update.Status;
        Control bar;
        if (s.Available && !_later)
        {
            var busy = s.State is UpdateState.Downloading or UpdateState.Installing;
            var now = Ui.Button(busy ? (s.State == UpdateState.Downloading ? "Downloading…" : "Installing…") : "Update now", () => AgentUpdate.NowAsync(_host));
            now.Classes.Add("accent");
            now.IsEnabled = !busy && update.CanUpdate;
            var later = Ui.Button("Later", () => { _later = true; ShowUpdate(); });
            later.Background = Brushes.Transparent;
            var text = s.State == UpdateState.Failed ? s.Message ?? "The update didn't install."
                : update.CanUpdate ? "The panel has a newer agent. Takes about 10 seconds; the agent restarts and keeps your launchers, panels and settings."
                : s.Message ?? "";
            bar = Bar(s.State == UpdateState.Failed ? StatusTone.Bad : StatusTone.Info, Glyphs.Download, $"Update ready: {s.Version}", text, now, later);
        }
        else
        {
            var check = Ui.Button(s.State == UpdateState.Checking ? "Checking…" : "Check now", async () => { _later = false; await update.CheckAsync(); });
            check.IsEnabled = s.State != UpdateState.Checking;
            var when = s.CheckedAt is { } at ? $"checked {AgentStatus.Ago(at, DateTimeOffset.UtcNow)}" : "not checked yet";
            bar = Bar(StatusTone.Neutral, Glyphs.Check, s.Available ? $"Update {s.Version} later" : "Up to date",
                $"{(s.Message is null or "Up to date." ? "This is the newest agent the panel has." : s.Message)} The agent asks the panel on start, when it reconnects and every 3 hours ({when}).", check);
        }
        _update.Content = bar;
    }

    private static Control Bar(StatusTone tone, string glyph, string title, string text, params Button[] actions)
    {
        var color = Ui.ToneColor(tone);
        var dock = new DockPanel();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        foreach (var a in actions) { a.Margin = new Thickness(0); buttons.Children.Add(a); }
        DockPanel.SetDock(buttons, Avalonia.Controls.Dock.Right);
        dock.Children.Add(buttons);
        var icon = Ui.GlyphText(glyph, 16);
        icon.Margin = new Thickness(0, 2, 12, 0);
        icon.VerticalAlignment = VerticalAlignment.Top;
        DockPanel.SetDock(icon, Avalonia.Controls.Dock.Left);
        dock.Children.Add(icon);
        dock.Children.Add(new StackPanel
        {
            Margin = new Thickness(0, 0, 12, 0),
            Children = { new TextBlock { Text = title, FontWeight = FontWeight.SemiBold }, new TextBlock { Text = text, FontSize = 12, Opacity = 0.85, TextWrapping = TextWrapping.Wrap } },
        });
        return new Border
        {
            Child = dock, Margin = new Thickness(0, 8, 0, 0), Padding = new Thickness(14, 10), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1),
            Background = new SolidColorBrush(color, 0.12), BorderBrush = new SolidColorBrush(color, 0.45),
        };
    }

    // ---- log

    /// <summary>Re-reads today's log; redraws only when it grew (or the filter changed).</summary>
    private void Refresh(bool force)
    {
        var all = AgentLog.ReadToday(FileLoggerProvider.DefaultDirectory);
        var last = all.Count > 0 ? all[^1].At : default;
        if (!force && all.Count == _shownCount && last == _shownLast) return;
        _shownCount = all.Count;
        _shownLast = last;
        var shown = AgentLog.Filter(all, _level, _search.Text);
        _lines.Children.Clear();
        var warnBg = new SolidColorBrush(Ui.ToneColor(StatusTone.Warn), 0.10);
        var badBg = new SolidColorBrush(Ui.ToneColor(StatusTone.Bad), 0.12);
        foreach (var e in shown)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("92,40,*"), Margin = new Thickness(0) };
            var time = new TextBlock { Text = e.At.ToString("HH:mm:ss"), FontFamily = Mono, FontSize = 12.5, Opacity = 0.55 };
            var level = new TextBlock { Text = e.Short, FontFamily = Mono, FontSize = 12.5, Opacity = e.IsWarning || e.IsError ? 1 : 0.55 };
            if (e.IsError || e.IsWarning) level.Foreground = new SolidColorBrush(Ui.ToneColor(e.IsError ? StatusTone.Bad : StatusTone.Warn));
            var message = new TextBlock { Text = e.Message, FontFamily = Mono, FontSize = 12.5, TextWrapping = TextWrapping.Wrap };
            Grid.SetColumn(level, 1);
            Grid.SetColumn(message, 2);
            row.Children.Add(time);
            row.Children.Add(level);
            row.Children.Add(message);
            _lines.Children.Add(new Border { Child = row, Padding = new Thickness(16, 3), Background = e.IsError ? badBg : e.IsWarning ? warnBg : Brushes.Transparent });
        }
        if (shown.Count == 0)
            _lines.Children.Add(new Border { Padding = new Thickness(16, 8), Child = Ui.Caption(all.Count == 0 ? "Nothing logged today yet." : "Nothing matches.") });
        _footer.Text = $"Today's log, newest first{(shown.Count >= 500 ? " (the latest 500)" : "")} · {Path.GetFileName(AgentLog.TodayFile(FileLoggerProvider.DefaultDirectory))} · updates live";
        _footer.Margin = new Thickness(0, 6, 0, 0);
    }

    private static void OpenFile()
    {
        var path = AgentLog.TodayFile(FileLoggerProvider.DefaultDirectory);
        var target = File.Exists(path) ? path : FileLoggerProvider.DefaultDirectory;
        if (File.Exists(target) || Directory.Exists(target)) Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
    }

    private async Task CopyDiagnosticsAsync()
    {
        var s = _host.Status();
        var options = _host.Settings?.Current ?? new AgentOptions { MachineId = s.ThisPc.Id };
        var hotkey = _host.Settings?.HotkeyState.ToString() ?? "unknown";
        var update = _host.Update?.Status is { } u ? $"{u.State}{(u.Version is { } v ? $" {v}" : "")}{(u.Message is { } m ? $" ({m})" : "")}" : "unknown";
        var text = AgentDiagnostics.Build(AgentCore.Version, AgentCore.BuildTime, options, _host.Settings?.ConfigPath ?? "", s.Connection, s.Headline, hotkey, update,
            AgentLog.ReadToday(FileLoggerProvider.DefaultDirectory), DateTimeOffset.Now);
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(text);
            _copied.Text = "Copied: version, settings (token masked), connection, and the last 200 log lines.";
        }
    }
}
