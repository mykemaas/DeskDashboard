using DeskDashboard.Contracts;
using DeskDashboard.KvmAgent.Ui;
using Microsoft.Extensions.Time.Testing;

namespace DeskDashboard.KvmAgent.Tests;

public sealed class AgentStatusTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 25, 16, 37, 0, TimeSpan.FromHours(-5));

    private static KvmStateDto Kvm(string? selected, SelectionConfidence c = SelectionConfidence.Confirmed, string? switching = null,
        MachinePowerState work = MachinePowerState.Asleep) =>
        new(selected, c, switching,
        [
            new("home", "Home", "#4FC3F7", 1, true, MachinePowerState.Awake, true, true, Now.AddSeconds(-4), ReportReason.Heartbeat, "0.1.0", AgentConnection.Hub),
            new("work", "Work", "#FFB74D", 2, work != MachinePowerState.Offline, work, false, false, Now.AddMinutes(-25), ReportReason.DisplayOff, "0.1.0", AgentConnection.Hub),
        ], Now);

    private static AgentStatus S(KvmStateDto? kvm, bool reachable = true, bool hub = true) =>
        AgentStatus.From("home", "Home", kvm, reachable, hub, Now.AddSeconds(-4), new AudioStateDto(42, false, "Speakers"), null,
            new SlackSummaryDto(2, 1), null, "Ctrl+Alt+Win+K", Now);

    [Fact]
    public void This_PC_with_the_keyboard()
    {
        var s = S(Kvm("home"));
        Assert.Equal(TrayLook.Selected, s.Tray);
        Assert.Equal("Home (this PC) has the keyboard", s.Headline);
        Assert.True(s.ThisPc.HasKeyboard);
        Assert.Equal("Asleep", s.OtherPc!.State);
        Assert.True(s.CanSwitch);
        Assert.Equal("2 unread (1 DM or mention)", s.SlackLine);
        Assert.Equal("Nothing right now", s.PanelLine);
    }

    [Fact]
    public void The_other_PC_with_the_keyboard()
    {
        var s = S(Kvm("work", work: MachinePowerState.Awake));
        Assert.Equal(TrayLook.Other, s.Tray);
        Assert.Equal("Work has the keyboard", s.Headline);
        Assert.True(s.OtherPc!.HasKeyboard);
    }

    [Fact]
    public void Switching_and_unknown()
    {
        Assert.Equal(TrayLook.Switching, S(Kvm("home", switching: "work")).Tray);
        Assert.False(S(Kvm("home", switching: "work")).CanSwitch);
        Assert.Equal(TrayLook.Unknown, S(Kvm(null, SelectionConfidence.Unknown)).Tray);
        Assert.Equal(TrayLook.Unknown, S(Kvm("home", SelectionConfidence.Ambiguous)).Tray);
    }

    [Fact]
    public void Unreachable_says_so_and_never_shows_stale_data_as_current()
    {
        var s = S(Kvm("home"), reachable: false, hub: false);
        Assert.Equal(TrayLook.Offline, s.Tray);
        Assert.Equal("Can't reach the panel", s.Headline);
        Assert.Equal("Last known", s.ThisPc.State);
        Assert.Equal("Unknown", s.OtherPc!.State);
        Assert.False(s.CanSwitch);
        Assert.StartsWith("Can't reach the panel since", s.Connection);
    }

    [Fact]
    public void No_state_yet_is_offline() => Assert.Equal(TrayLook.Offline, S(null).Tray);

    [Fact]
    public void Ages_read_naturally()
    {
        Assert.Equal("4 s ago", AgentStatus.Ago(Now.AddSeconds(-4), Now));
        Assert.Equal("3 min ago", AgentStatus.Ago(Now.AddMinutes(-3), Now));
        Assert.Equal("2 h ago", AgentStatus.Ago(Now.AddHours(-2), Now));
    }

    [Fact]
    public void One_click_opens_the_flyout_two_open_the_window()
    {
        var time = new FakeTimeProvider();
        var sorter = new ClickSorter(TimeSpan.FromMilliseconds(500), time);
        var events = new List<string>();
        sorter.Single += (_, _) => events.Add("single");
        sorter.Double += (_, _) => events.Add("double");

        sorter.Click();
        time.Advance(TimeSpan.FromMilliseconds(499));
        Assert.Empty(events);
        time.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(["single"], events);

        sorter.Click();
        time.Advance(TimeSpan.FromMilliseconds(200));
        sorter.Click();
        time.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(["single", "double"], events);
    }
}
