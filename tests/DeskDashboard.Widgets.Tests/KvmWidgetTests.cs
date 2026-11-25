using Avalonia;
using Avalonia.Headless.XUnit;
using DeskDashboard.Contracts;
using DeskDashboard.Core.Kvm;
using DeskDashboard.Core.UI;
using DeskDashboard.Core.Widgets;
using DeskDashboard.Widgets.Kvm;
using Microsoft.Extensions.Time.Testing;

namespace DeskDashboard.Widgets.Tests;

public sealed class KvmWidgetTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 25, 15, 0, 0, TimeSpan.Zero);

    private static MachineStateDto Machine(string id, int port, bool online = true, MachinePowerState power = MachinePowerState.Awake,
        bool input = false, bool seen = true) =>
        new(id, char.ToUpperInvariant(id[0]) + id[1..], "#000000", port, online, online ? power : power == MachinePowerState.Asleep ? power : MachinePowerState.Offline,
            online && input, online && input, seen ? Now : null, seen ? ReportReason.Heartbeat : null, seen ? "0.1.0" : null,
            online ? AgentConnection.Hub : AgentConnection.None);

    private static KvmStateDto State(string? selected, SelectionConfidence confidence, string? switching = null,
        MachineStateDto? home = null, MachineStateDto? work = null) =>
        new(selected, confidence, switching,
            [home ?? Machine("home", 1, input: selected == "home"), work ?? Machine("work", 2, input: selected == "work")], Now);

    private static KvmButtonState Button(KvmStateDto s, string id, string? unconfirmed = null) =>
        KvmButtonState.From(s, s.Machines.Single(m => m.Id == id), unconfirmed);

    // ---- Visual states (design/02 § KVM button) ----------------------------------------------------------

    [Fact]
    public void Selected_confirmed_is_filled_with_input_glyphs()
    {
        var s = State("home", SelectionConfidence.Confirmed);
        var home = Button(s, "home");

        Assert.True(home.Selected);
        Assert.False(home.Inferred);
        Assert.Equal("Selected · Awake", home.StateLine);
        Assert.True(home.ShowKeyboard && home.ShowMouse);
        Assert.Equal("HomeInkBrush", home.DotKey);
        Assert.Equal("HOME", home.Name);
        Assert.True(home.HomeAccent);
        Assert.False(Button(s, "work").HomeAccent);
    }

    [Fact]
    public void Not_selected_shows_its_power_state()
    {
        var s = State("home", SelectionConfidence.Confirmed, work: Machine("work", 2, power: MachinePowerState.DisplayOff));
        var work = Button(s, "work");

        Assert.False(work.Selected);
        Assert.Equal("Display off", work.StateLine);
        Assert.Equal("WarnBrush", work.DotKey);
        Assert.False(work.ShowKeyboard);
    }

    [Fact]
    public void Inferred_selection_is_filled_at_70_percent_without_glyphs()
    {
        var s = State("work", SelectionConfidence.Inferred, work: Machine("work", 2, online: false, power: MachinePowerState.Asleep));
        var work = Button(s, "work");

        Assert.True(work.Selected);
        Assert.True(work.Inferred);
        Assert.Equal("Selected? · Asleep or off", work.StateLine);
        Assert.False(work.ShowKeyboard);
        Assert.False(work.Offline); // filled buttons are never dimmed
    }

    [Fact]
    public void Switching_target_shows_the_dashed_state()
    {
        var s = State("home", SelectionConfidence.Confirmed, switching: "work");
        var work = Button(s, "work");

        Assert.True(work.Switching);
        Assert.True(work.ShowRefresh);
        Assert.False(work.ShowAlert);
        Assert.Equal("Switching…", work.StateLine);
        Assert.True(Button(s, "home").Selected); // the old PC stays filled until confirmed
    }

    [Fact]
    public void Ambiguous_is_filled_with_a_warning()
    {
        var s = State("work", SelectionConfidence.Ambiguous, home: Machine("home", 1, input: true));
        var work = Button(s, "work");

        Assert.True(work.Selected);
        Assert.True(work.Warn);
        Assert.True(work.ShowAlert);
        Assert.Equal("Both PCs report the keyboard", work.StateLine);
    }

    [Fact]
    public void Unknown_last_known_is_not_filled_but_warned()
    {
        var s = State("home", SelectionConfidence.Unknown, home: Machine("home", 1, online: false), work: Machine("work", 2, online: false));
        var home = Button(s, "home");

        Assert.False(home.Selected);
        Assert.True(home.Warn);
        Assert.Equal("Last known · not confirmed", home.StateLine);
    }

    [Fact]
    public void Offline_and_never_seen_PCs()
    {
        var s = State(null, SelectionConfidence.Unknown,
            home: Machine("home", 1, online: false, seen: false), work: Machine("work", 2, online: false));

        Assert.Equal("No agent", Button(s, "home").StateLine);
        Assert.Equal("Offline", Button(s, "work").StateLine);
        Assert.True(Button(s, "work").Offline);
        Assert.Equal("Text3Brush", Button(s, "work").DotKey);
    }

    [Fact]
    public void Unconfirmed_target_shows_retry()
    {
        var s = State("home", SelectionConfidence.Confirmed);
        var work = Button(s, "work", unconfirmed: "work");

        Assert.True(work.Warn);
        Assert.Equal("Not confirmed · tap to retry", work.StateLine);
    }

    // ---- Behaviour ------------------------------------------------------------------------------------------

    private static (KvmWidgetViewModel Vm, FakeState State, FakeSwitch Switch, OverlayService Overlay) Create(KvmStateDto initial)
    {
        var state = new FakeState(initial);
        var sw = new FakeSwitch();
        var overlay = new OverlayService();
        var vm = new KvmWidgetViewModel(new KvmWidgetOptions(), state, sw, overlay, new FakeTimeProvider(Now)) { ViewHeight = 296 };
        return (vm, state, sw, overlay);
    }

    [AvaloniaFact]
    public void Tap_position_picks_the_button()
    {
        var (vm, _, _, _) = Create(State("home", SelectionConfidence.Confirmed));

        Assert.Equal(0, vm.ButtonAt(10));
        Assert.Equal(0, vm.ButtonAt(142));
        Assert.Null(vm.ButtonAt(148));   // the 12 px gap
        Assert.Equal(1, vm.ButtonAt(154));
        Assert.Equal(1, vm.ButtonAt(290));
    }

    [AvaloniaFact]
    public void Tapping_the_other_PC_switches_and_the_selected_one_does_nothing()
    {
        var (vm, _, sw, _) = Create(State("home", SelectionConfidence.Confirmed));

        vm.OnTap(new Point(100, 50));    // Home: selected
        Assert.Empty(sw.Selected);

        vm.OnTap(new Point(100, 250));   // Work
        Assert.Equal(["work"], sw.Selected);
    }

    [AvaloniaFact]
    public void Taps_while_switching_are_ignored()
    {
        var (vm, _, sw, _) = Create(State("home", SelectionConfidence.Confirmed, switching: "work"));

        vm.OnTap(new Point(100, 250));
        Assert.Empty(sw.Selected);
    }

    [AvaloniaFact]
    public async Task Unconfirmed_switch_warns_until_a_report_settles_it()
    {
        var (vm, state, sw, _) = Create(State("home", SelectionConfidence.Confirmed));
        sw.Result = new SwitchResult(SwitchOutcome.Unconfirmed, "work", 1, null, "No confirmation within 5 s.");

        vm.Select("work");
        await vm.LastSwitch!;
        await WaitFor(() => vm.Buttons[1].Warn);
        Assert.Equal("Not confirmed · tap to retry", vm.Buttons[1].StateLine);

        state.Set(State("work", SelectionConfidence.Confirmed));
        await WaitFor(() => !vm.Buttons[1].Warn);
        Assert.True(vm.Buttons[1].Selected);
    }

    [AvaloniaFact]
    public void State_changes_update_the_buttons()
    {
        var (vm, state, _, _) = Create(State("home", SelectionConfidence.Confirmed));
        state.Set(State("work", SelectionConfidence.Confirmed));

        Assert.False(vm.Buttons[0].Selected);
        Assert.True(vm.Buttons[1].Selected);
        Assert.Equal(WidgetStatus.Ok, vm.Status);
    }

    [AvaloniaFact]
    public void No_machines_is_an_error()
    {
        var (vm, _, _, _) = Create(new KvmStateDto(null, SelectionConfidence.Unknown, null, [], Now));

        Assert.Equal(WidgetStatus.Error, vm.Status);
        Assert.Contains("admin site", vm.ErrorMessage);
    }

    [AvaloniaFact]
    public void Long_press_opens_the_diagnostics()
    {
        var (vm, _, _, overlay) = Create(State("home", SelectionConfidence.Confirmed));
        vm.OnLongPress(new Point(100, 50));

        var diag = Assert.IsType<KvmDiagnosticsViewModel>(overlay.Current);
        Assert.Equal("Home has the keyboard and mouse (confirmed)", diag.Selection);
        Assert.Equal(2, diag.Rows.Count);
        Assert.Equal("Live connection", diag.Rows[0].Connection);
        Assert.Equal("Keyboard yes · mouse yes", diag.Rows[0].Input);
    }

    [AvaloniaFact]
    public async Task Diagnostics_pulse_needs_two_taps()
    {
        var sw = new FakeSwitch();
        var time = new FakeTimeProvider(Now);
        var diag = new KvmDiagnosticsViewModel(new FakeState(State("home", SelectionConfidence.Confirmed)), sw, time);

        await diag.PulseCommand.ExecuteAsync(null);
        Assert.True(diag.IsPulseArmed);
        Assert.Equal(0, sw.Pulses);

        await diag.PulseCommand.ExecuteAsync(null);
        Assert.Equal(1, sw.Pulses);
        Assert.False(diag.IsPulseArmed);
        Assert.NotNull(diag.PulseResult);

        // Armed but not tapped again: disarms after 3 s.
        await diag.PulseCommand.ExecuteAsync(null);
        time.Advance(TimeSpan.FromSeconds(4));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.False(diag.IsPulseArmed);
        Assert.Equal(1, sw.Pulses);
    }

    [Theory]
    [InlineData(0.4, "just now")]
    [InlineData(12, "12 s ago")]
    [InlineData(150, "2 min ago")]
    [InlineData(3 * 3600 + 120, "3 h 2 min ago")]
    public void Ages_read_naturally(double seconds, string expected) =>
        Assert.Equal(expected, KvmDiagnosticsViewModel.Ago(TimeSpan.FromSeconds(seconds)));

    private static async Task WaitFor(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            await Task.Delay(5);
        }
        Assert.True(condition());
    }

    private sealed class FakeState(KvmStateDto initial) : IKvmState
    {
        public KvmStateDto Current { get; private set; } = initial;
        public event EventHandler<KvmStateDto>? Changed;

        public void Set(KvmStateDto s)
        {
            Current = s;
            Changed?.Invoke(this, s);
        }
    }

    private sealed class FakeSwitch : IKvmSwitch
    {
        public List<string> Selected { get; } = [];
        public int Pulses { get; private set; }
        public SwitchResult Result { get; set; } = new(SwitchOutcome.Confirmed, null, 1, 2700, null);
        public bool IsHardware => false;

        public Task<SwitchResult> SelectAsync(string machineId, string requestedBy, CancellationToken ct = default)
        {
            Selected.Add(machineId);
            return Task.FromResult(Result);
        }

        public Task<SwitchResult> ToggleAsync(string requestedBy, CancellationToken ct = default) => Task.FromResult(Result);

        public Task<SwitchResult> PulseOnceAsync(string requestedBy, CancellationToken ct = default)
        {
            Pulses++;
            return Task.FromResult(new SwitchResult(SwitchOutcome.Unconfirmed, null, 1, null, "Pressed once."));
        }
    }
}
