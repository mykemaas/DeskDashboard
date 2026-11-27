using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using DeskDashboard.Contracts;
using DeskDashboard.Core.Integrations;
using DeskDashboard.Core.Kvm;
using DeskDashboard.Core.PcControl;
using DeskDashboard.Core.UI;
using DeskDashboard.Widgets.ClaudeUsage;
using DeskDashboard.Widgets.Kvm;
using DeskDashboard.Widgets.Slack;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace DeskDashboard.Widgets.Tests;

public sealed class IntegrationWidgetTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private static MachineStateDto M(string id, int port) =>
        new(id, char.ToUpperInvariant(id[0]) + id[1..], "", port, true, MachinePowerState.Awake, true, true, Now, ReportReason.Heartbeat, "0.1.0", AgentConnection.Hub);

    private static KvmStateDto Kvm(string selected) => new(selected, SelectionConfidence.Confirmed, null, [M("home", 1), M("work", 2)], Now);

    private sealed class FakeKvm(KvmStateDto s) : IKvmState
    {
        public KvmStateDto Current { get; } = s;
        public event EventHandler<KvmStateDto>? Changed { add { } remove { } }
    }

    private sealed class FakePc : IPcControl
    {
        public List<string> Sent { get; } = [];
        public string? DefaultTarget => "home";
        public event EventHandler<string>? Changed { add { } remove { } }
        public PcControlSnapshot Get(string machineId) => new(machineId, null, []);
        public string? IconPath(string hash) => null;
        private Task<CommandResult> Ok() => Task.FromResult(CommandResult.Done);
        public Task<CommandResult> SetVolumeAsync(string? m, int v, CancellationToken ct = default) => Ok();
        public Task<CommandResult> StepVolumeAsync(string? m, int d, CancellationToken ct = default) => Ok();
        public Task<CommandResult> SetMuteAsync(string? m, bool muted, CancellationToken ct = default) => Ok();
        public Task<CommandResult> ToggleMuteAsync(string? m, CancellationToken ct = default) => Ok();
        public Task<CommandResult> LaunchAsync(string? m, string id, CancellationToken ct = default) => Ok();
        public Task<CommandResult> InvokeButtonAsync(string? m, string p, string b, CancellationToken ct = default) => Ok();
        public Task<CommandResult> OpenSlackAsync(string m, string? id, CancellationToken ct = default) { Sent.Add($"open {m} {id}"); return Ok(); }
        public Task<CommandResult> JoinMeetingAsync(string machineId, string eventId, CancellationToken ct = default) => Task.FromResult(CommandResult.Done);
        public Task SlackSeenAsync() { Sent.Add("seen"); return Task.CompletedTask; }
    }

    private sealed class Options(IntegrationOptions value) : IOptionsMonitor<IntegrationOptions>
    {
        public IntegrationOptions CurrentValue { get; } = value;
        public IntegrationOptions Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<IntegrationOptions, string?> listener) => null;
    }

    private static SlackNotificationDto N(string id, SlackKind kind, string sender = "Alex K", DateTimeOffset? at = null) =>
        new(id, "Acme", kind == SlackKind.DirectMessage ? "Direct message" : "#build", sender, null, kind, at ?? Now, true);

    private static void Pump()
    {
        for (var i = 0; i < 5; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
    }

    // ---- Slack state, badges, feed, banner ------------------------------------------------------------------

    [Fact]
    public void Slack_state_keeps_the_latest_50_per_PC_ignores_resends_and_only_banners_fresh_ones()
    {
        var slack = new SlackState();
        var arrived = new List<SlackItem>();
        slack.Arrived += (_, i) => arrived.Add(i);
        for (var i = 0; i < 60; i++) slack.Add("work", N($"w{i}", SlackKind.DirectMessage, at: Now.AddSeconds(i)));
        Assert.Equal(50, slack.Feed().Count);
        Assert.Equal("w59", slack.Feed()[0].Notification.Id);

        slack.Add("work", N("w59", SlackKind.DirectMessage)); // a reconnect resends
        slack.Add("home", N("old", SlackKind.Mention, at: Now.AddHours(-1)));
        Assert.Equal(60, arrived.Count); // the resend and the old one: no banner
        Assert.NotNull(slack.Find("home", "old"));
    }

    [Fact]
    public void A_resent_notification_with_a_preview_replaces_the_old_one_without_a_banner()
    {
        var slack = new SlackState();
        var banners = 0;
        slack.Arrived += (_, _) => banners++;
        slack.Add("work", N("1", SlackKind.DirectMessage));
        slack.Add("work", N("1", SlackKind.DirectMessage) with { Preview = "lunch?" });
        Assert.Equal("lunch?", Assert.Single(slack.Feed()).Notification.Preview);
        Assert.Equal(1, banners);

        var item = new SlackItemViewModel(new SlackItem("work", N("2", SlackKind.DirectMessage) with { Preview = "" }, false), "Work", false, "now");
        Assert.Equal("No message text in Slack's notification", item.PreviewText);
    }

    [Fact]
    public void A_subscription_without_limits_shows_the_telemetry_value_and_why()
    {
        var at = DateTimeOffset.UtcNow;
        var view = new ClaudeUsageView("home", new ClaudeUsageDto(ClaudeMode.Subscription, null, at, null, null,
            new SpendReading(4.2m, null, at.ToString("yyyy-MM"), true, "api-value", TodayUsd: 1m), [], "otel",
            "Session and week limits come from a terminal claude session's status line; VS Code and the desktop app don't show one."), null, null, TimeSpan.Zero);
        var row = ClaudeRows.Build(M("home", 1), view, new ClaudeDisplayOptions(), at, TimeZoneInfo.Utc);
        var m = Assert.Single(row.Meters);
        Assert.Equal(("Usage est.", "$4.20", " at API prices"), (m.Label, m.Value, m.Unit));
        Assert.Contains("terminal", row.Message);

        var empty = ClaudeRows.Build(M("home", 1), view with { Usage = view.Usage with { Spend = null } }, new ClaudeDisplayOptions(), at, TimeZoneInfo.Utc);
        Assert.False(empty.HasMeters); // no empty "–" meters: just the explanation
        Assert.Contains("VS Code", empty.Message);
    }

    [AvaloniaFact]
    public void KVM_buttons_show_Slack_and_Claude_badges()
    {
        var slack = new SlackState();
        var claude = new ClaudeUsageState();
        var vm = new KvmWidgetViewModel(new KvmWidgetOptions(), new FakeKvm(Kvm("home")), slack: slack, claude: claude,
            integrations: new Options(new IntegrationOptions()));
        slack.SetSummary("work", new SlackSummaryDto(3, 1));
        slack.SetSummary("home", new SlackSummaryDto(1, 0));
        claude.Set("home", new ClaudeUsageDto(ClaudeMode.Subscription, null, Now, new UsageWindow(93, Now.AddHours(2)), null, null, [], "statusline"));
        Pump();

        var home = vm.Buttons.Single(b => b.Id == "home");
        var work = vm.Buttons.Single(b => b.Id == "work");
        Assert.Equal(["1", "93%"], home.BadgeList.Select(b => b.Text));
        Assert.True(home.BadgeList[0].Quiet); // only threads/keywords
        Assert.True(home.BadgeList[0].OnFilled); // Home is selected
        Assert.True(home.BadgeList[1].Danger);
        Assert.False(home.ShowKeyboard); // the badges take the glyphs' place
        Assert.True(Assert.Single(work.BadgeList).Strong); // a DM or mention among them
        Assert.False(work.BadgeList[0].Home);
    }

    [AvaloniaFact]
    public async Task Opening_the_feed_marks_everything_seen_and_items_open_on_their_PC()
    {
        var slack = new SlackState();
        var pc = new FakePc();
        slack.Add("work", N("1", SlackKind.DirectMessage));
        slack.SetSummary("work", new SlackSummaryDto(1, 1));
        var feed = new SlackFeedViewModel(slack, new FakeKvm(Kvm("home")), pc);
        var item = Assert.Single(feed.Items);
        Assert.Equal("Preview off on Work", item.PreviewText);
        Assert.Equal(0, slack.Summary("work").Unseen);
        Assert.True(slack.Feed()[0].Seen);
        Assert.Contains("seen", pc.Sent);

        await feed.OpenAsync(item);
        Assert.Equal("Opened on Work", item.Result);
        Assert.Contains("open work 1", pc.Sent);
    }

    [Theory]
    [InlineData(SlackKind.DirectMessage, true, false, false, true)]
    [InlineData(SlackKind.Mention, true, false, false, true)]
    [InlineData(SlackKind.Thread, true, false, false, false)]
    [InlineData(SlackKind.Mention, true, true, false, false)]   // DMs only
    [InlineData(SlackKind.DirectMessage, false, false, false, false)] // banners off
    [InlineData(SlackKind.DirectMessage, true, false, true, false)]  // a context panel is up
    [InlineData(SlackKind.DirectMessage, true, false, false, false, true)] // night mode or the screen is off
    public void Banner_quiet_rules(SlackKind kind, bool banners, bool dmsOnly, bool panel, bool shown, bool quiet = false) =>
        Assert.Equal(shown, new SlackDisplayOptions { Banners = banners, DmsOnly = dmsOnly }.ShouldBanner(new SlackItem("work", N("1", kind), false), panel, quiet));

    // ---- Claude Code ------------------------------------------------------------------------------------------

    [Fact]
    public void A_window_past_its_reset_shows_reset_and_same_account_shares_the_newest_reading()
    {
        var claude = new ClaudeUsageState();
        claude.Set("home", new ClaudeUsageDto(ClaudeMode.Subscription, null, Now.AddMinutes(-30),
            new UsageWindow(80, Now.AddMinutes(-1)), new UsageWindow(40, Now.AddDays(3)), null, [], "statusline"));
        claude.Set("work", new ClaudeUsageDto(ClaudeMode.Subscription, null, Now,
            new UsageWindow(12, Now.AddHours(4)), new UsageWindow(41, Now.AddDays(3)), null, [], "statusline"));

        var home = claude.View("home", Now, sameAccount: false)!;
        Assert.True(home.Session!.Muted);
        Assert.Equal(0, home.Session.UsedPercent);
        Assert.Equal(40, home.Week!.UsedPercent);

        var shared = claude.View("home", Now, sameAccount: true)!;
        Assert.Equal(12, shared.Session!.UsedPercent); // Work's newer reading
    }

    [Fact]
    public void Rows_show_meters_by_mode_with_thresholds_and_budgets()
    {
        var o = new ClaudeDisplayOptions();
        var utc = TimeZoneInfo.Utc;
        var at = new DateTimeOffset(2026, 11, 25, 15, 0, 0, TimeSpan.Zero);
        var sub = new ClaudeUsageView("home", new ClaudeUsageDto(ClaudeMode.Subscription, null, at, null, null, null,
            [new ClaudeSessionDto("k", "fix tests", "Opus 5.5", 40, 1.2m, at)], "statusline"),
            new WindowView(91, at.AddHours(1).AddMinutes(40), false), new WindowView(76, new DateTimeOffset(2026, 11, 30, 9, 0, 0, TimeSpan.Zero), false), TimeSpan.Zero);
        var row = ClaudeRows.Build(M("home", 1), sub, o, at, utc);
        Assert.Equal("Subscription", row.ModeChip);
        Assert.Equal(("Session", "91", MeterLevel.Danger, "resets 4:40 PM"), (row.Meters[0].Label, row.Meters[0].Value, row.Meters[0].Level, row.Meters[0].Caption));
        Assert.Equal((MeterLevel.Warn, "resets Mon 9:00 AM"), (row.Meters[1].Level, row.Meters[1].Caption));
        Assert.Equal("1 active", row.ActiveText);
        Assert.Null(row.AgeText);

        var api = new ClaudeUsageView("work", new ClaudeUsageDto(ClaudeMode.ApiSpend, null, at.AddMinutes(-20), null, null,
            new SpendReading(18.4m, 50m, "2026-11", true, "budget", TodayUsd: 2.1m), [], "statusline+otel"), null, null, TimeSpan.FromMinutes(20));
        var spend = ClaudeRows.Build(M("work", 2), api, o, at, utc);
        var m = Assert.Single(spend.Meters);
        Assert.Equal(("Spend est.", "$18.40", " of $50.00 budget", "November · today $2.10"), (m.Label, m.Value, m.Unit, m.Caption));
        Assert.Equal("as of 20 min ago", spend.AgeText);

        var off = ClaudeRows.Build(M("work", 2), new ClaudeUsageView("work", new ClaudeUsageDto(ClaudeMode.NotConnected, null, at, null, null, null, [], "none",
            "Connect Claude Code in the agent's editor (Integrations)."), null, null, TimeSpan.Zero), o, at, utc);
        Assert.False(off.HasMeters);
        Assert.Contains("Connect", off.Message);
    }

    [AvaloniaFact]
    public void The_widget_has_a_row_per_PC()
    {
        var claude = new ClaudeUsageState();
        var vm = new ClaudeUsageWidgetViewModel(new ClaudeUsageOptions(), claude, new FakeKvm(Kvm("home")), time: new FakeTimeProvider(Now));
        Assert.Equal(["Home", "Work"], vm.Rows.Select(r => r.MachineName));
        Assert.All(vm.Rows, r => Assert.True(r.HasMessage));
    }
}
