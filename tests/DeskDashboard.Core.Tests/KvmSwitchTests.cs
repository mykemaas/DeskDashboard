using DeskDashboard.Contracts;
using DeskDashboard.Core.Kvm;
using Microsoft.Extensions.Time.Testing;

namespace DeskDashboard.Core.Tests;

public sealed class KvmSwitchTests : IDisposable
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 25, 15, 0, 0, TimeSpan.Zero));
    private readonly KvmStateService _state;
    private readonly RecordingDriver _driver = new();
    private readonly KvmSwitchService _switch;

    public KvmSwitchTests()
    {
        var options = new TestOptionsMonitor<KvmOptions>(new KvmOptions
        {
            Machines =
            [
                new KvmMachine { Id = "home", DisplayName = "Home", Port = 1 },
                new KvmMachine { Id = "work", DisplayName = "Work", Port = 2 },
            ],
        });
        _state = new KvmStateService(options, time: _time);
        _driver.Clock = _time;
        _switch = new KvmSwitchService(_driver, _state, options, time: _time);
    }

    public void Dispose() => _state.Dispose();

    private void Report(string id, bool input, ReportReason reason = ReportReason.Change) =>
        Assert.Null(_state.Accept(new KvmReport(id, id, input, input, true, _time.GetUtcNow(), reason, "t"), AgentConnection.Hub));

    private void HomeSelected()
    {
        Report("home", input: true, ReportReason.Startup);
        Report("work", input: false, ReportReason.Startup);
    }

    /// <summary>Advances fake time in small steps (letting thread-pool continuations run) until the condition holds.</summary>
    private async Task AdvanceUntil(Func<bool> condition, int maxSteps = 200)
    {
        for (var i = 0; i < maxSteps && !condition(); i++)
        {
            _time.Advance(TimeSpan.FromMilliseconds(100));
            await Task.Delay(5);
        }
        Assert.True(condition(), "Condition not met.");
    }

    [Fact]
    public async Task Already_selected_PC_is_a_no_op()
    {
        HomeSelected();
        var result = await _switch.SelectAsync("home", "test");

        Assert.Equal(SwitchOutcome.AlreadySelected, result.Outcome);
        Assert.Equal(0, _driver.Pulses);
    }

    [Fact]
    public async Task Unknown_machine_is_refused()
    {
        var result = await _switch.SelectAsync("laptop", "test");

        Assert.Equal(SwitchOutcome.Refused, result.Outcome);
        Assert.Equal(0, _driver.Pulses);
    }

    [Fact]
    public async Task Target_reporting_input_confirms_after_one_press()
    {
        HomeSelected();
        _driver.OnPulse = n => { Report("home", input: false); Report("work", input: true); };

        var result = await _switch.SelectAsync("work", "test");

        Assert.Equal(SwitchOutcome.Confirmed, result.Outcome);
        Assert.Equal("work", result.MachineId);
        Assert.Equal(1, result.Pulses);
        Assert.Equal("work", _state.Current.SelectedMachineId);
        Assert.Null(_state.Current.SwitchingTo);
    }

    [Fact]
    public async Task Previous_PC_losing_input_confirms_an_asleep_target()
    {
        Report("home", input: true, ReportReason.Startup); // Work is offline (asleep or off)
        _driver.OnPulse = _ => Report("home", input: false);

        var result = await _switch.SelectAsync("work", "test");

        Assert.Equal(SwitchOutcome.Confirmed, result.Outcome);
        Assert.Equal(1, result.Pulses);
    }

    [Fact]
    public async Task Switching_flag_is_set_while_waiting()
    {
        HomeSelected();
        string? during = null;
        _driver.OnPulse = _ => { during = _state.Current.SwitchingTo; Report("work", input: true); Report("home", input: false); };

        await _switch.SelectAsync("work", "test");

        Assert.Equal("work", during);
        Assert.Null(_state.Current.SwitchingTo);
    }

    [Fact]
    public async Task No_confirmation_is_unconfirmed_after_the_window_with_one_press()
    {
        HomeSelected();
        var task = _switch.SelectAsync("work", "test");

        await AdvanceUntil(() => task.IsCompleted);
        var result = await task;

        Assert.Equal(SwitchOutcome.Unconfirmed, result.Outcome);
        Assert.Equal(1, _driver.Pulses);
        Assert.Contains("5 s", result.Message);
        Assert.Null(_state.Current.SwitchingTo);
    }

    [Fact]
    public async Task Wrong_PC_from_an_unknown_state_presses_again_after_the_lockout()
    {
        // Nothing known: both PCs online, both absent.
        Report("home", input: false, ReportReason.Startup);
        Report("work", input: false, ReportReason.Startup);
        _driver.OnPulse = n =>
        {
            if (n == 1) Report("home", input: true);                       // landed on Home
            else { Report("home", input: false); Report("work", input: true); }
        };

        var task = _switch.SelectAsync("work", "test");
        await AdvanceUntil(() => task.IsCompleted);
        var result = await task;

        Assert.Equal(SwitchOutcome.Confirmed, result.Outcome);
        Assert.Equal(2, result.Pulses);
        Assert.True(_driver.Times[1] - _driver.Times[0] >= TimeSpan.FromMilliseconds(3000), "Lockout not respected.");
    }

    [Fact]
    public async Task Never_more_than_two_presses()
    {
        Report("home", input: false, ReportReason.Startup);
        Report("work", input: false, ReportReason.Startup);
        // Lands on Home every time (a broken toggle): Home keeps reporting the keyboard.
        _driver.OnPulse = _ => Report("home", input: true);

        var task = _switch.SelectAsync("work", "test");
        await AdvanceUntil(() => task.IsCompleted);
        var result = await task;

        Assert.Equal(SwitchOutcome.Unconfirmed, result.Outcome);
        Assert.Equal(2, _driver.Pulses); // the second press stays on Home, so it times out rather than pressing a third time
        Assert.Equal(2, result.Pulses);
    }

    [Fact]
    public async Task A_second_request_while_switching_is_refused_not_queued()
    {
        HomeSelected();
        var first = _switch.SelectAsync("work", "test");
        var second = await _switch.SelectAsync("work", "test");

        Assert.Equal(SwitchOutcome.Refused, second.Outcome);
        Assert.Contains("in progress", second.Message);
        await AdvanceUntil(() => first.IsCompleted);
        Assert.Equal(1, _driver.Pulses);
    }

    [Fact]
    public async Task Toggle_goes_to_the_other_PC()
    {
        HomeSelected();
        _driver.OnPulse = _ => { Report("home", input: false); Report("work", input: true); };

        var result = await _switch.ToggleAsync("hotkey (home)");

        Assert.Equal(SwitchOutcome.Confirmed, result.Outcome);
        Assert.Equal("work", result.MachineId);
    }

    [Fact]
    public async Task Toggle_from_unknown_confirms_wherever_it_lands()
    {
        _driver.OnPulse = _ => Report("work", input: true);

        var result = await _switch.ToggleAsync("hotkey (work)");

        Assert.Equal(SwitchOutcome.Confirmed, result.Outcome);
        Assert.Equal("work", result.MachineId);
        Assert.Equal(1, result.Pulses);
    }

    [Fact]
    public async Task Pulse_once_respects_the_lockout()
    {
        await _switch.PulseOnceAsync("admin");
        var second = _switch.PulseOnceAsync("admin");
        await Task.Delay(20);
        Assert.Equal(1, _driver.Pulses);

        await AdvanceUntil(() => second.IsCompleted);
        Assert.Equal(2, _driver.Pulses);
        Assert.True(_driver.Times[1] - _driver.Times[0] >= TimeSpan.FromMilliseconds(3000));
    }

    [Fact]
    public async Task Fake_driver_simulates_both_agents_after_a_press()
    {
        HomeSelected();
        var fake = new FakeKvmSwitchDriver(_state, simulate: true, _time);
        var options = new TestOptionsMonitor<KvmOptions>(new KvmOptions
        {
            Machines = [new KvmMachine { Id = "home", Port = 1 }, new KvmMachine { Id = "work", Port = 2 }],
        });
        var service = new KvmSwitchService(fake, _state, options, time: _time);

        var task = service.SelectAsync("work", "test");
        await AdvanceUntil(() => task.IsCompleted);

        // Confirmed as soon as Home reports the keyboard gone; Work's own report follows 400 ms later.
        Assert.Equal(SwitchOutcome.Confirmed, (await task).Outcome);
        await AdvanceUntil(() => _state.Current is { SelectedMachineId: "work", Confidence: SelectionConfidence.Confirmed });
        Assert.Equal(1, fake.Pulses);
    }

    private sealed class RecordingDriver : IKvmSwitchDriver
    {
        public string Name => "recording";
        public bool IsHardware => false;
        public int Pulses => Times.Count;
        public List<DateTimeOffset> Times { get; } = [];
        public Action<int>? OnPulse { get; set; }
        public TimeProvider? Clock { get; set; }

        public Task PulseAsync(TimeSpan duration, CancellationToken ct)
        {
            Times.Add(Clock?.GetUtcNow() ?? DateTimeOffset.MinValue);
            OnPulse?.Invoke(Times.Count);
            return Task.CompletedTask;
        }
    }
}
