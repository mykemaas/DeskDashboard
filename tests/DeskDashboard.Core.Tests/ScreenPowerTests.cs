using DeskDashboard.Contracts;
using DeskDashboard.Core.ContextPanels;
using DeskDashboard.Core.Kvm;
using DeskDashboard.Core.Screen;
using Microsoft.Extensions.Time.Testing;

namespace DeskDashboard.Core.Tests;

public sealed class ScreenPowerTests : IDisposable
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 25, 22, 0, 0, TimeSpan.Zero));
    private readonly FakeKvm _kvm = new();
    private readonly RecordingPower _power = new();
    private readonly TestOptionsMonitor<ScreenOptions> _options = new(new ScreenOptions());
    private readonly ContextPanelState _panels = new();
    private ScreenPowerService? _service;

    private ScreenPowerService Create()
    {
        _service = new ScreenPowerService(_kvm, _power, _options, _panels, _time);
        return _service;
    }

    public void Dispose() => _service?.Dispose();

    private void Advance(int seconds) => _time.Advance(TimeSpan.FromSeconds(seconds));

    [Fact]
    public void Stays_on_while_a_pc_is_awake()
    {
        _kvm.Set(("home", MachinePowerState.Awake), ("work", MachinePowerState.Asleep));
        var s = Create();
        Advance(600);
        Assert.Equal(ScreenState.On, s.Current.State);
        Assert.Equal("Home is awake", s.Current.Reason);
        Assert.Empty(_power.Calls);
    }

    [Fact]
    public void Turns_off_after_the_grace_period_when_every_pc_is_idle()
    {
        _kvm.Set(("home", MachinePowerState.Asleep), ("work", MachinePowerState.Offline));
        var s = Create();
        Assert.Equal(ScreenState.Grace, s.Current.State);
        Assert.Equal(_time.GetUtcNow().AddSeconds(60), s.Current.OffAt);
        Advance(59);
        Assert.Equal(ScreenState.Grace, s.Current.State);
        Advance(1);
        Assert.Equal(ScreenState.Off, s.Current.State);
        Assert.Equal([false], _power.Calls);
    }

    [Fact]
    public void A_pc_waking_during_grace_cancels_it()
    {
        _kvm.Set(("home", MachinePowerState.Asleep), ("work", MachinePowerState.Asleep));
        var s = Create();
        Advance(30);
        _kvm.Set(("home", MachinePowerState.Awake), ("work", MachinePowerState.Asleep));
        Assert.Equal(ScreenState.On, s.Current.State);
        Advance(120);
        Assert.Equal(ScreenState.On, s.Current.State);
        Assert.Empty(_power.Calls);
    }

    [Fact]
    public void A_pc_waking_turns_the_screen_on_at_once()
    {
        _kvm.Set(("home", MachinePowerState.Asleep), ("work", MachinePowerState.Asleep));
        var s = Create();
        Advance(60);
        _kvm.Set(("home", MachinePowerState.Asleep), ("work", MachinePowerState.Awake));
        Assert.Equal(ScreenState.On, s.Current.State);
        Assert.Equal([false, true], _power.Calls);
    }

    [Fact]
    public void Display_off_counts_as_idle_unless_turned_off()
    {
        _kvm.Set(("home", MachinePowerState.DisplayOff), ("work", MachinePowerState.Offline));
        var s = Create();
        Assert.Equal(ScreenState.Grace, s.Current.State);

        _options.Set(new ScreenOptions { TreatDisplayOffAsAsleep = false });
        Assert.Equal(ScreenState.On, s.Current.State);
    }

    [Fact]
    public void A_tap_while_off_wakes_it_for_the_touch_wake_time_and_is_swallowed()
    {
        _kvm.Set(("home", MachinePowerState.Asleep), ("work", MachinePowerState.Asleep));
        var s = Create();
        Advance(60);
        Assert.True(s.NoteTouch());
        Assert.Equal(ScreenState.TouchWake, s.Current.State);
        Assert.False(s.NoteTouch()); // the screen is on now: a normal tap
        Advance(29);
        Assert.Equal(ScreenState.TouchWake, s.Current.State);
        Advance(1);
        Assert.Equal(ScreenState.Off, s.Current.State);
        Assert.Equal([false, true, false], _power.Calls);
    }

    [Fact]
    public void Touching_during_touch_wake_extends_it()
    {
        _kvm.Set(("home", MachinePowerState.Asleep), ("work", MachinePowerState.Asleep));
        var s = Create();
        Advance(60);
        s.NoteTouch();
        Advance(20);
        s.NoteTouch();
        Advance(20);
        Assert.Equal(ScreenState.TouchWake, s.Current.State);
        Advance(10);
        Assert.Equal(ScreenState.Off, s.Current.State);
    }

    [Fact]
    public void Touching_during_grace_restarts_it()
    {
        _kvm.Set(("home", MachinePowerState.Asleep), ("work", MachinePowerState.Asleep));
        var s = Create();
        Advance(50);
        Assert.False(s.NoteTouch());
        Assert.Equal(_time.GetUtcNow().AddSeconds(60), s.Current.OffAt);
        Advance(59);
        Assert.Equal(ScreenState.Grace, s.Current.State);
        Advance(1);
        Assert.Equal(ScreenState.Off, s.Current.State);
    }

    [Fact]
    public void Off_now_holds_until_a_pc_wakes()
    {
        _kvm.Set(("home", MachinePowerState.Awake), ("work", MachinePowerState.Asleep));
        var s = Create();
        s.TurnOffNow();
        Assert.Equal(ScreenState.Off, s.Current.State);
        Assert.Equal(ScreenOverride.OffNow, s.Current.Override);
        Advance(600);
        Assert.Equal(ScreenState.Off, s.Current.State); // Home was already awake: that isn't waking

        _kvm.Set(("home", MachinePowerState.Awake), ("work", MachinePowerState.Awake));
        Assert.Equal(ScreenState.On, s.Current.State);
        Assert.Equal(ScreenOverride.None, s.Current.Override);
    }

    [Fact]
    public void Off_now_counts_a_pc_that_sleeps_and_wakes_again()
    {
        _kvm.Set(("home", MachinePowerState.Awake), ("work", MachinePowerState.Asleep));
        var s = Create();
        s.TurnOffNow();
        _kvm.Set(("home", MachinePowerState.DisplayOff), ("work", MachinePowerState.Asleep));
        _kvm.Set(("home", MachinePowerState.Awake), ("work", MachinePowerState.Asleep));
        Assert.Equal(ScreenState.On, s.Current.State);
    }

    [Fact]
    public void Off_now_ends_on_a_tap()
    {
        _kvm.Set(("home", MachinePowerState.Awake), ("work", MachinePowerState.Asleep));
        var s = Create();
        s.TurnOffNow();
        Assert.True(s.NoteTouch());
        Assert.Equal(ScreenState.On, s.Current.State); // Home is awake, so it stays on
        Assert.Equal(ScreenOverride.None, s.Current.Override);
    }

    [Fact]
    public void Keep_on_overrides_the_rules_until_cleared()
    {
        _kvm.Set(("home", MachinePowerState.Asleep), ("work", MachinePowerState.Asleep));
        var s = Create();
        s.SetKeepOn(true);
        Advance(600);
        Assert.Equal(ScreenState.On, s.Current.State);
        Assert.Equal("Kept on", s.Current.Reason);

        s.SetKeepOn(false);
        Assert.Equal(ScreenState.Grace, s.Current.State);
        Advance(60);
        Assert.Equal(ScreenState.Off, s.Current.State);
    }

    [Fact]
    public void Method_none_never_turns_off()
    {
        _options.Set(new ScreenOptions { Method = ScreenMethod.None });
        _kvm.Set(("home", MachinePowerState.Asleep), ("work", MachinePowerState.Asleep));
        var s = Create();
        Advance(600);
        Assert.Equal(ScreenState.On, s.Current.State);
    }

    [Fact]
    public void No_machines_configured_never_turns_off()
    {
        _kvm.Set();
        var s = Create();
        Advance(600);
        Assert.Equal(ScreenState.On, s.Current.State);
    }

    [Fact]
    public void A_context_panel_on_the_selected_pc_wakes_the_screen()
    {
        _kvm.Selected = "work";
        _kvm.Set(("home", MachinePowerState.Asleep), ("work", MachinePowerState.Asleep));
        var s = Create();
        Advance(60);

        _panels.Set("home", new ActiveProfileDto(Profile("zoom")));
        Assert.Equal(ScreenState.Off, s.Current.State); // not the selected PC

        _panels.Set("work", new ActiveProfileDto(Profile("zoom")));
        Assert.Equal(ScreenState.TouchWake, s.Current.State);
    }

    [Fact]
    public void A_shorter_grace_setting_applies_to_the_next_grace()
    {
        _options.Set(new ScreenOptions { OffGraceSeconds = 10 });
        _kvm.Set(("home", MachinePowerState.Asleep), ("work", MachinePowerState.Asleep));
        var s = Create();
        Advance(10);
        Assert.Equal(ScreenState.Off, s.Current.State);
    }

    private static PanelProfileDto Profile(string id) =>
        new(id, id, [new PanelGroupDto("", [new PanelButtonDto("b", "B", "mic")])]);

    private sealed class RecordingPower : IScreenPower
    {
        public List<bool> Calls { get; } = [];
        public string Name => "Test";

        public Task SetOnAsync(bool on)
        {
            lock (Calls) Calls.Add(on);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeKvm : IKvmState
    {
        public string? Selected { get; set; }
        public KvmStateDto Current { get; private set; } = new(null, SelectionConfidence.Unknown, null, [], DateTimeOffset.UnixEpoch);
        public event EventHandler<KvmStateDto>? Changed;

        public void Set(params (string Id, MachinePowerState Power)[] machines)
        {
            Current = new KvmStateDto(Selected, SelectionConfidence.Confirmed, null,
                machines.Select(m => new MachineStateDto(m.Id, char.ToUpperInvariant(m.Id[0]) + m.Id[1..], "#fff", 1,
                    m.Power != MachinePowerState.Offline, m.Power, false, false, null, null, null, AgentConnection.None)).ToList(),
                DateTimeOffset.UnixEpoch);
            Changed?.Invoke(this, Current);
        }
    }
}
