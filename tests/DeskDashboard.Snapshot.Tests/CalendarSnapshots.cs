using Avalonia.Headless.XUnit;
using DeskDashboard.Contracts;
using DeskDashboard.Core.Calendar;
using DeskDashboard.Core.Kvm;
using DeskDashboard.Core.PcControl;
using DeskDashboard.Widgets.Calendar;
using Microsoft.Extensions.Time.Testing;

namespace DeskDashboard.Snapshot.Tests;

/// <summary>The Calendar widget at its panel width (420): Work's Teams meeting 4 minutes away (amber, Join) and a personal one after.</summary>
public sealed class CalendarSnapshots
{
    private static readonly TimeSpan Offset = TimeSpan.FromHours(-5);
    private static readonly DateTimeOffset Now = new(2026, 11, 27, 10, 26, 0, Offset);

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Calendar(bool night)
    {
        var time = new FakeTimeProvider(Now.ToUniversalTime());
        time.SetLocalTimeZone(TimeZoneInfo.CreateCustomTimeZone("Test-5", Offset, "Test-5", "Test-5"));
        var state = new CalendarState();
        state.Set("work", new CalendarDto(Now, [
            new CalendarEventDto("standup", "Platform standup", Now.AddMinutes(4), Now.AddMinutes(19), false, JoinProvider: "Teams"),
            new CalendarEventDto("review", "Design review: agent settings", Now.AddMinutes(94), Now.AddMinutes(124), false),
        ]));
        state.Set("feed:Personal", new CalendarDto(Now, [
            new CalendarEventDto("bday", "Sam's birthday", new DateTimeOffset(2026, 11, 27, 0, 0, 0, Offset), new DateTimeOffset(2026, 11, 28, 0, 0, 0, Offset), true),
        ]));
        var vm = new CalendarWidgetViewModel(new CalendarWidgetOptions(), state, new Kvm(), new NoPc(), time: time);
        Snapshot.Match($"calendar-{(night ? "night" : "day")}", vm, 420, night);
    }

    private static MachineStateDto Machine(string id, string name, int port) =>
        new(id, name, port == 1 ? "#4FC3F7" : "#FFB74D", port, true, MachinePowerState.Awake, true, true, Now, ReportReason.Heartbeat, "0.1.0", AgentConnection.Hub);

    private sealed class Kvm : IKvmState
    {
        public KvmStateDto Current { get; } = new("work", SelectionConfidence.Confirmed, null, [Machine("home", "Home", 1), Machine("work", "Work", 2)], Now);
        public event EventHandler<KvmStateDto>? Changed { add { } remove { } }
    }

    private sealed class NoPc : IPcControl
    {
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
        public Task<CommandResult> JoinMeetingAsync(string m, string id, CancellationToken ct = default) => Ok();
        public Task SlackSeenAsync() => Task.CompletedTask;
    }
}
