using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.Input.Platform;
using DeskDashboard.Contracts;
using DeskDashboard.KvmAgent.Integrations;
// Short names for the Avalonia types used here.
using Button = Avalonia.Controls.Button;
using ComboBox = Avalonia.Controls.ComboBox;
using Control = Avalonia.Controls.Control;
using HorizontalAlignment = Avalonia.Layout.HorizontalAlignment;
using Orientation = Avalonia.Layout.Orientation;
using UserControl = Avalonia.Controls.UserControl;
using Brushes = Avalonia.Media.Brushes;
using Color = Avalonia.Media.Color;
using NumericUpDown = Avalonia.Controls.NumericUpDown;
using ProgressBar = Avalonia.Controls.ProgressBar;
using TextBox = Avalonia.Controls.TextBox;

namespace DeskDashboard.KvmAgent.Ui;

/// <summary>
/// Integrations (agent design 05, Phase 8.6): Slack and Claude Code, each led by its live status, with problems said
/// plainly. Changes apply at once (integrations.json; Connect, Disconnect and the cost events edit ~/.claude/settings.json
/// with a backup).
/// </summary>
internal sealed class IntegrationsPage : UserControl
{
    private static readonly (string Label, ClaudeMode? Mode)[] Modes =
    [
        ("Automatic", null), ("Claude subscription (session and week)", ClaudeMode.Subscription), ("Gateway spend limit", ClaudeMode.GatewaySpend),
        ("API key: spend against a budget", ClaudeMode.ApiSpend), ("Bedrock, Vertex or Foundry", ClaudeMode.CloudSpend),
    ];

    private readonly IntegrationSettingsStore _store;
    private readonly SlackCollector _slack;
    private readonly ClaudeUsageCollector _claude;
    private readonly CalendarCollector? _calendar;
    private readonly ClaudeConnector _connector = new();
    private readonly StackPanel _body = new() { Spacing = 4 };
    private readonly Border _message = new() { IsVisible = false, CornerRadius = new CornerRadius(6), Padding = new Thickness(12, 8), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 0, 8) };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(5) };
    private bool _expanded;

    public IntegrationsPage(IAgentUiHost host, IntegrationSettingsStore store, SlackCollector slack, ClaudeUsageCollector claude, CalendarCollector? calendar = null)
    {
        _store = store;
        _slack = slack;
        _claude = claude;
        _calendar = calendar;
        if (calendar is not null) calendar.Changed += (_, _) => Dispatcher.UIThread.Post(AutoBuild);
        Content = new StackPanel
        {
            Children =
            {
                new TextBlock { Text = "Integrations", FontSize = 28, FontWeight = FontWeight.SemiBold },
                Ui.Caption("What this PC shares with the panel. Changes apply at once."),
                new Border { Height = 12 },
                _message,
                _body,
            },
        };
        _store.Changed += (_, _) => Dispatcher.UIThread.Post(AutoBuild);
        host.Changed += (_, _) => Dispatcher.UIThread.Post(AutoBuild);
        _timer.Tick += (_, _) => AutoBuild();
        AttachedToVisualTree += (_, _) => { Build(); _timer.Start(); };
        DetachedFromVisualTree += (_, _) => _timer.Stop();
    }

    private void Say(string? text, bool ok)
    {
        _message.IsVisible = text is not null;
        if (text is null) return;
        var color = Ui.ToneColor(ok ? StatusTone.Ok : StatusTone.Bad);
        _message.Background = new SolidColorBrush(color, 0.15);
        _message.BorderBrush = new SolidColorBrush(color, 0.5);
        _message.Child = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
    }

    private void Save(Func<IntegrationSettings, IntegrationSettings> change)
    {
        try { _store.Update(change); }
        catch (IOException ex) { Say($"Couldn't save {IntegrationSettingsStore.FileName}: {ex.Message}", ok: false); }
    }

    /// <summary>A refresh that doesn't pull a field out from under you: skipped while you're typing in one.</summary>
    private void AutoBuild()
    {
        if (!IsVisible || TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is TextBox) return;
        Build();
    }

    /// <summary>Rebuilt from the settings and the collectors (every 5 s while open, and on each change).</summary>
    private void Build()
    {
        var s = _store.Current;
        var now = DateTimeOffset.Now;
        _body.Children.Clear();

        // ---- Slack
        var slack = IntegrationStatus.Slack(s.Slack, _slack.Summary, _slack.Problem, _slack.LastNotificationAt, now);
        var slackOn = new ToggleSwitch { IsChecked = s.Slack.Enabled, OnContent = "", OffContent = "", VerticalAlignment = VerticalAlignment.Center };
        slackOn.IsCheckedChanged += (_, _) => Save(x => x with { Slack = x.Slack with { Enabled = slackOn.IsChecked == true } });
        _body.Children.Add(Header("S", "#611F69", "Slack", slack, slackOn));
        if (slack.Problem is not null)
        {
            var retry = Ui.Button("Try again", async () => { await _slack.PollAsync(); Build(); });
            _body.Children.Add(InfoBar(slack.Tone, slack.ProblemTitle!, slack.Problem, retry, Copy(slack.Problem)));
        }
        var preview = new ToggleSwitch { IsChecked = s.Slack.ShowPreview, IsEnabled = s.Slack.Enabled, OnContent = "On", OffContent = "Off" };
        preview.IsCheckedChanged += (_, _) => Save(x => x with { Slack = x.Slack with { ShowPreview = preview.IsChecked == true } });
        _body.Children.Add(Option("Include the message text", "The first 120 characters. Off: the panel shows who and where only. The Pi keeps them in memory, never on disk.", preview));
        var chips = new WrapPanel();
        foreach (var (kind, label) in new[] { (SlackKind.DirectMessage, "Direct messages"), (SlackKind.Mention, "Mentions"), (SlackKind.Thread, "Thread replies"), (SlackKind.Keyword, "Keywords and channel alerts") })
        {
            var k = kind;
            var chip = new ToggleButton
            {
                Content = (s.Slack.Kinds.Contains(kind) ? "✓ " : "") + label, IsChecked = s.Slack.Kinds.Contains(kind), IsEnabled = s.Slack.Enabled,
                CornerRadius = new CornerRadius(14), Padding = new Thickness(12, 4), Margin = new Thickness(0, 0, 6, 6), FontSize = 12,
            };
            chip.Click += (_, _) => Save(x => x with
            {
                Slack = x.Slack with { Kinds = chip.IsChecked == true ? [.. x.Slack.Kinds.Append(k).Distinct()] : [.. x.Slack.Kinds.Where(y => y != k)] },
            });
            chips.Children.Add(chip);
        }
        _body.Children.Add(Option("Tell the panel about", null, chips));

        // ---- Claude Code
        var usage = _claude.Current();
        var relay = RelayPath();
        var lastRun = RelayRun.Read();
        var claude = IntegrationStatus.Claude(s.Claude, usage, _connector.ManagedStatusLine, _claude.OtlpProblem, File.Exists(relay), now, lastRun);
        var connect = s.Claude.Connected
            ? Ui.Button("Disconnect", () => Connect(false))
            : Ui.Button("Connect", () => Connect(true));
        if (!s.Claude.Connected) connect.Classes.Add("accent");
        connect.IsEnabled = s.Claude.Connected || !_connector.ManagedStatusLine && File.Exists(relay);
        connect.Margin = new Thickness(0);
        var claudeHeader = Header(">_", "#D97757", "Claude Code", claude, connect);
        claudeHeader.Margin = new Thickness(0, 20, 0, 0);
        if (claudeHeader is Border { Child: StackPanel inner } && usage.Session is { } session)
            inner.Children.Add(Meters(session, usage.Week));
        _body.Children.Add(claudeHeader);
        if (claude.Problem is not null)
            _body.Children.Add(claude.ProblemTitle is null ? new Border { Padding = new Thickness(62, 4, 0, 4), Child = Ui.Caption(claude.Problem) } : InfoBar(claude.Tone, claude.ProblemTitle, claude.Problem));
        if (s.Claude.Connected && Projects().Where(p => !p.HasRelay).ToList() is { Count: > 0 } own)
        {
            var add = Ui.Button("Add the relay there", () =>
            {
                var r = _connector.ConnectProjects(_store.Current.Claude, RelayPath(), own.Select(p => p.Dir));
                Save(x => x with { Claude = r.Settings });
                _projectsAt = default;
                Say(r.Message, r.Ok);
                Build();
            });
            var names = string.Join(", ", own.Select(p => p.Name));
            _body.Children.Add(InfoBar(StatusTone.Warn, $"{own.Count} project{(own.Count == 1 ? "" : "s")} set{(own.Count == 1 ? "s" : "")} its own status line: {names}",
                "Project settings win over yours, so Claude Code sessions there run that status line instead of the relay and send no limits. Adding the relay keeps their status line showing (in each project's settings.local.json, never the shared settings.json).", add));
        }
        if (!s.Claude.Connected && claude.Problem is null)
            _body.Children.Add(new Border { Padding = new Thickness(62, 4, 0, 4), Child = Ui.Caption("Connect sets Claude Code's status line to the agent's relay (your own status line keeps running behind it) and backs up its settings first. Disconnect puts everything back.") });

        ClaudeMode? detected = usage.Mode is ClaudeMode.NotConnected ? null : usage.Mode;
        var mode = new ComboBox
        {
            Width = 300,
            ItemsSource = Modes.Select((m, i) => i == 0 ? $"Automatic{(detected is { } d && s.Claude.Mode is null ? $" ({IntegrationStatus.ModeWords(d)})" : "")}" : m.Label).ToList(),
            SelectedIndex = Math.Max(0, Array.FindIndex(Modes, m => m.Mode == s.Claude.Mode)),
        };
        mode.SelectionChanged += (_, _) => { if (mode.SelectedIndex >= 0 && Modes[mode.SelectedIndex].Mode != _store.Current.Claude.Mode) Save(x => x with { Claude = x.Claude with { Mode = Modes[mode.SelectedIndex].Mode } }); };
        _body.Children.Add(Option("Show usage as", "Automatic reads it from claude auth status", mode));
        var applies = IntegrationStatus.BudgetApplies(s.Claude.Mode ?? detected);
        var budget = new NumericUpDown { Value = s.Claude.MonthlyBudgetUsd, Minimum = 0, Maximum = 100000, Increment = 10, Width = 140, FormatString = "0", PlaceholderText = "none", IsEnabled = applies };
        budget.ValueChanged += (_, e) => Save(x => x with { Claude = x.Claude with { MonthlyBudgetUsd = e.NewValue is { } v && v > 0 ? v : null } });
        var budgetRow = Option("Monthly budget ($)", applies ? "Shown against this month's spend. The Console's real limits can't be read." : "Only for API-key or cloud usage", budget);
        budgetRow.Opacity = applies ? 1 : 0.55;
        _body.Children.Add(budgetRow);
        _body.Children.Add(HowItConnects(s, relay, lastRun, now));

        // ---- Calendar (Phase 9)
        if (_calendar is not null)
        {
            var cal = IntegrationStatus.Calendar(s.Calendar, _calendar.Current, now);
            var calOn = new ToggleSwitch { IsChecked = s.Calendar.Enabled, OnContent = "", OffContent = "", VerticalAlignment = VerticalAlignment.Center };
            calOn.IsCheckedChanged += (_, _) => Save(x => x with { Calendar = x.Calendar with { Enabled = calOn.IsChecked == true } });
            var calHeader = Header("31", "#0F6CBD", "Calendar", cal, calOn);
            calHeader.Margin = new Thickness(0, 20, 0, 0);
            _body.Children.Add(calHeader);
            if (cal.ProblemTitle is not null) _body.Children.Add(InfoBar(cal.Tone, cal.ProblemTitle, cal.Problem!));
            var titles = new ToggleSwitch { IsChecked = s.Calendar.ShowTitles, IsEnabled = s.Calendar.Enabled, OnContent = "On", OffContent = "Off" };
            titles.IsCheckedChanged += (_, _) => Save(x => x with { Calendar = x.Calendar with { ShowTitles = titles.IsChecked == true } });
            _body.Children.Add(Option("Show meeting titles", "Off: the panel shows \"Busy\" and the time. Attendees, location and the body never leave this PC; a Teams or Zoom link stays here too (Join asks this PC to open it).", titles));
        }
    }

    private IReadOnlyList<ProjectStatusLine> _projects = [];
    private DateTimeOffset _projectsAt;

    /// <summary>Projects with their own status line (re-read every 30 s: ~/.claude.json can be large).</summary>
    private IReadOnlyList<ProjectStatusLine> Projects()
    {
        if (DateTimeOffset.UtcNow - _projectsAt > TimeSpan.FromSeconds(30))
        {
            _projects = _connector.ProjectStatusLines();
            _projectsAt = DateTimeOffset.UtcNow;
        }
        return _projects;
    }

    /// <summary>The relay next to this exe, else the installed one (a development build runs from elsewhere).</summary>
    private static string RelayPath()
    {
        var here = Path.Combine(AppContext.BaseDirectory, ClaudeConnector.RelayFileName);
        var installed = Path.Combine(Installer.InstallDir, ClaudeConnector.RelayFileName);
        return File.Exists(here) || !File.Exists(installed) ? here : installed;
    }

    private void Connect(bool connect)
    {
        var current = _store.Current.Claude;
        var result = connect
            ? _connector.Connect(current, RelayPath())
            : _connector.Disconnect(current);
        if (result.Ok) Save(s => s with { Claude = result.Settings });
        Say(result.Message, result.Ok);
        _ = _claude.RefreshAuthAsync();
        Build();
    }

    private Control HowItConnects(IntegrationSettings s, string relay, RelayRun? lastRun, DateTimeOffset now)
    {
        var installed = s.Claude.Connected && File.Exists(relay);
        var telemetry = new ToggleSwitch { IsChecked = s.Claude.Telemetry, OnContent = "On", OffContent = "Off" };
        telemetry.IsCheckedChanged += (_, _) =>
        {
            var r = _connector.SetTelemetry(_store.Current.Claude, telemetry.IsChecked == true);
            if (r.Ok) Save(x => x with { Claude = r.Settings });
            Say(r.Message, r.Ok);
        };
        var backup = Ui.Button("Open folder", () =>
        {
            if (Directory.Exists(_connector.ClaudeDir)) Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_connector.ClaudeDir}\"") { UseShellExecute = true })?.Dispose();
        });
        var expander = new Expander
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsExpanded = _expanded,
            Header = new StackPanel { Margin = new Thickness(46, 0, 0, 0), Children = { new TextBlock { Text = "How it connects" }, Ui.Caption("Status line relay and cost events · changes apply to Claude Code sessions started after") } },
            Content = new StackPanel
            {
                Spacing = 2,
                Children =
                {
                    Option("Status line relay", $"Session and week limits. Your own status line still runs behind it. Only terminal sessions draw a status line. {(lastRun is null ? "Claude Code hasn't run it yet." : lastRun.Describe(now) + ".")}",
                        Ui.Pill(installed ? "Installed" : s.Claude.Connected ? "Missing" : "Not installed", installed ? StatusTone.Ok : s.Claude.Connected ? StatusTone.Bad : StatusTone.Neutral), indent: 16),
                    Option("Cost events (OpenTelemetry, this PC only)", "Spend from every session, VS Code included. Takes effect for sessions started after you change it.", telemetry, indent: 16),
                    Option("Projects with their own status line", Projects() is { Count: > 0 } ps ? string.Join(" · ", ps.Select(p => $"{p.Name}: {(p.HasRelay ? "relay added" : "no relay")}")) : "None: every project uses yours",
                        new Border(), indent: 16),
                    Option("Backup of your Claude settings", $"{_connector.BackupPath}{(File.Exists(_connector.BackupPath) ? "" : " (made on Connect)")} · Disconnect restores what Connect changed", backup, indent: 16),
                },
            },
        };
        expander.Expanding += (_, _) => _expanded = true;
        expander.Collapsing += (_, _) => _expanded = false;
        return expander;
    }

    // ---- builders

    private static Border Header(string letters, string color, string title, IntegrationLine line, Control right)
    {
        var icon = new Border
        {
            Width = 36, Height = 36, CornerRadius = new CornerRadius(8), Background = new SolidColorBrush(Color.Parse(color)), VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = letters, Foreground = Brushes.White, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto") };
        grid.Children.Add(icon);
        var text = new StackPanel { Margin = new Thickness(14, 0), VerticalAlignment = VerticalAlignment.Center, Children = { new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeight.SemiBold }, Ui.Caption(line.Subtitle) } };
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        var pill = Ui.Pill(line.Pill, line.Tone);
        pill.Margin = new Thickness(0, 0, 12, 0);
        Grid.SetColumn(pill, 2);
        grid.Children.Add(pill);
        right.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(right, 3);
        grid.Children.Add(right);
        var card = Ui.Card(new StackPanel { Children = { grid } });
        card.Margin = new Thickness(0, 0, 0, 4);
        return card;
    }

    private static Control Meters(UsageWindow session, UsageWindow? week)
    {
        Control Meter(string name, UsageWindow w) => new StackPanel
        {
            Spacing = 6,
            Children =
            {
                new DockPanel { Children = { WithDock(Ui.Caption($"resets {Resets(w.ResetsAt)}"), Avalonia.Controls.Dock.Right), new TextBlock { Text = name, FontSize = 12 } } },
                new ProgressBar { Minimum = 0, Maximum = 100, Value = w.UsedPercent, Height = 6, MinHeight = 6 },
            },
        };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,24,*"), Margin = new Thickness(50, 14, 0, 0) };
        grid.Children.Add(Meter("Session (5 h)", session));
        if (week is not null)
        {
            var wk = Meter("Week", week);
            Grid.SetColumn(wk, 2);
            grid.Children.Add(wk);
        }
        return grid;
    }

    private static string Resets(DateTimeOffset at)
    {
        var local = at.ToLocalTime();
        return local.Date == DateTime.Today ? local.ToString("t") : local.ToString("ddd t");
    }

    private static Control WithDock(Control c, Dock d) { DockPanel.SetDock(c, d); return c; }

    private static Control Option(string title, string? caption, Control right, double indent = 62)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), MinHeight = 48, Margin = new Thickness(indent, 0, 0, 0) };
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 6, 16, 6), Children = { new TextBlock { Text = title } } };
        if (caption is not null) text.Children.Add(Ui.Caption(caption));
        grid.Children.Add(text);
        right.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);
        var b = new Border { Child = grid, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(0, 0, 16, 0) };
        b.Bind(Border.BorderBrushProperty, b.GetResourceObservable("AgentStrokeBrush"));
        return b;
    }

    private static Control InfoBar(StatusTone tone, string title, string text, params Control[] actions)
    {
        var color = Ui.ToneColor(tone);
        var dock = new DockPanel();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        foreach (var a in actions) { a.Margin = new Thickness(0); buttons.Children.Add(a); }
        DockPanel.SetDock(buttons, Avalonia.Controls.Dock.Right);
        dock.Children.Add(buttons);
        dock.Children.Add(new StackPanel
        {
            Margin = new Thickness(0, 0, 12, 0),
            Children = { new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap }, new TextBlock { Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap, Opacity = 0.85 } },
        });
        return new Border
        {
            Child = dock, Margin = new Thickness(0, 4), Padding = new Thickness(14, 10), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1),
            Background = new SolidColorBrush(color, 0.12), BorderBrush = new SolidColorBrush(color, 0.45),
        };
    }

    private Button Copy(string details) => Ui.Button("Copy details", async () =>
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard) await clipboard.SetTextAsync(details);
    });
}
