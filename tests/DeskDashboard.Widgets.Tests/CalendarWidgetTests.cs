using Avalonia.Headless.XUnit;
using DeskDashboard.Contracts;
using DeskDashboard.Core.Calendar;
using DeskDashboard.Core.Kvm;
using DeskDashboard.Core.PcControl;
using DeskDashboard.Widgets.Calendar;
using Microsoft.Extensions.Time.Testing;

namespace DeskDashboard.Widgets.Tests;

public sealed class CalendarWidgetTests
{
    private static readonly DateTimeOffset T = new(2026, 11, 27, 15, 0, 0, TimeSpan.Zero);

    private static MachineStateDto M(string id, int port) =>
        new(id, char.ToUpperInvariant(id[0]) + id[1..], "", port, true, MachinePowerState.Awake, true, true, T, ReportReason.Heartbeat, "0.1.0", AgentConnection.Hub);

    private sealed class FakeKvm : IKvmState
    {
        public KvmStateDto Current { get; } = new("work", SelectionConfidence.Confirmed, null, [M("home", 1), M("work", 2)], T);
        public event EventHandler<KvmStateDto>? Changed { add { } remove { } }
    }

    private sealed class FakePc : IPcControl
    {
        public List<string> Joined { get; } = [];
        public string? DefaultTarget => "work";
        public event EventHandler<string>? Changed { add { } remove { } }
        public PcControlSnapshot Get(string machineId) => new(machineId, null, []);
        public string? IconPath(string hash) => null;
        private static Task<CommandResult> Ok() => Task.FromResult(CommandResult.Done);
        public Task<CommandResult> SetVolumeAsync(string? m, int v, CancellationToken ct = default) => Ok();
        public Task<CommandResult> StepVolumeAsync(string? m, int d, CancellationToken ct = default) => Ok();
        public Task<CommandResult> SetMuteAsync(string? m, bool muted, CancellationToken ct = default) => Ok();
        public Task<CommandResult> ToggleMuteAsync(string? m, CancellationToken ct = default) => Ok();
        public Task<CommandResult> LaunchAsync(string? m, string id, CancellationToken ct = default) => Ok();
        public Task<CommandResult> InvokeButtonAsync(string? m, string p, string b, CancellationToken ct = default) => Ok();
        public Task<CommandResult> OpenSlackAsync(string m, string? id, CancellationToken ct = default) => Ok();
        public Task<CommandResult> JoinMeetingAsync(string machineId, string eventId, CancellationToken ct = default) { Joined.Add($"{machineId}/{eventId}"); return Ok(); }
        public Task SlackSeenAsync() => Task.CompletedTask;
    }

    private static CalendarEventDto E(string id, int startMin, int lengthMin, string title = "Meeting", string? join = null, bool allDay = false) =>
        new(id, title, T.AddMinutes(startMin), T.AddMinutes(startMin + lengthMin), allDay, JoinProvider: join);

    [Theory]
    [InlineData(12, "in 12 min")]
    [InlineData(125, "in 2 h 5 min")]
    [InlineData(0.5, "starting")]
    [InlineData(-5, "now · 25 min left")]
    public void Countdowns_read_naturally(double startMin, string expected) =>
        Assert.Equal(expected, CalendarText.Countdown(new CalendarEventDto("x", "", T.AddMinutes(startMin), T.AddMinutes(startMin < 0 ? 25 + startMin + 5 : startMin + 30), false), T, TimeZoneInfo.Utc));

    [Fact]
    public void Phases_change_colour_in_the_last_minutes_and_while_on()
    {
        Assert.Equal(MeetingPhase.Later, CalendarText.Phase(E("a", 6, 30), T, 5));
        Assert.Equal(MeetingPhase.Soon, CalendarText.Phase(E("a", 5, 30), T, 5));
        Assert.Equal(MeetingPhase.On, CalendarText.Phase(E("a", -1, 30), T, 5));
        Assert.Equal(MeetingPhase.Past, CalendarText.Phase(E("a", -40, 30), T, 5));
        Assert.Equal("1 h", CalendarText.Span(TimeSpan.FromMinutes(60)));
    }

    [Fact]
    public void Sources_get_their_names_and_colours()
    {
        var kvm = new FakeKvm();
        Assert.Equal(("Work", "work"), CalendarText.Source("work", kvm));
        Assert.Equal(("Home", "home"), CalendarText.Source("home", kvm));
        Assert.Equal(("Personal", "personal"), CalendarText.Source("feed:Personal", kvm));
    }

    [AvaloniaFact]
    public async Task The_widget_leads_with_the_next_meeting_and_joins_through_its_pc()
    {
        var state = new CalendarState();
        var time = new FakeTimeProvider(T);
        var pc = new FakePc();
        state.Set("work", new CalendarDto(T, [E("standup", 8, 15, "Standup", "Teams"), E("review", 60, 30, "Design review")]));
        state.Set("feed:Personal", new CalendarDto(T, [E("bday", -900, 1440, "Sam's birthday", allDay: true)]));
        var vm = new CalendarWidgetViewModel(new CalendarWidgetOptions(), state, new FakeKvm(), pc, time: time);

        Assert.Equal("Next meeting", vm.Header);
        Assert.Equal("Standup", vm.Lead!.Title);
        Assert.Equal("in 8 min", vm.Lead.Countdown);
        Assert.True(vm.Lead.CanJoin); // 10 min before
        Assert.False(vm.Lead.IsSoon);
        Assert.Equal("Design review", vm.Then!.Title);
        Assert.Equal("All day: Sam's birthday", vm.AllDay);

        time.Advance(TimeSpan.FromMinutes(4));
        vm.Refresh();
        Assert.True(vm.Lead!.IsSoon);

        await vm.JoinCommand.ExecuteAsync(vm.Lead);
        Assert.Equal([$"work/standup"], pc.Joined);
        Assert.Equal("Opened on Work", vm.Lead.Result);

        time.Advance(TimeSpan.FromMinutes(5));
        vm.Refresh();
        Assert.Equal("Now", vm.Header);
        Assert.True(vm.Lead!.IsOn);
    }

    [AvaloniaFact]
    public void Nothing_left_says_so_and_no_calendars_says_how_to_add_one()
    {
        var empty = new CalendarWidgetViewModel(new CalendarWidgetOptions(), new CalendarState(), new FakeKvm(), new FakePc(), time: new FakeTimeProvider(T));
        Assert.False(empty.HasLead);
        Assert.Contains("admin site", empty.EmptyText);

        var state = new CalendarState();
        state.Set("work", new CalendarDto(T, [E("old", -120, 30)]));
        var done = new CalendarWidgetViewModel(new CalendarWidgetOptions(), state, new FakeKvm(), new FakePc(), time: new FakeTimeProvider(T));
        Assert.False(done.HasLead);
        Assert.Equal("Nothing more today or tomorrow.", done.EmptyText);
    }

    [AvaloniaFact]
    public void The_agenda_dims_past_meetings_and_shows_join_only_near_the_time()
    {
        var state = new CalendarState();
        state.Set("work", new CalendarDto(T, [E("past", -120, 30, "Earlier"), E("soon", 5, 30, "Standup", "Teams"), E("later", 180, 30, "Retro", "Zoom")]));
        var agenda = new CalendarAgendaViewModel(state, new FakeKvm(), new FakePc(), new CalendarWidgetOptions(), new FakeTimeProvider(T));
        var rows = agenda.Today.Concat(agenda.Tomorrow).ToDictionary(r => r.Title);
        Assert.True(rows["Earlier"].IsPast);
        Assert.True(rows["Standup"].CanJoin);
        Assert.False(rows["Retro"].CanJoin);
    }
}
