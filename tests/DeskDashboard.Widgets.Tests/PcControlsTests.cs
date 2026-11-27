using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using DeskDashboard.Contracts;
using DeskDashboard.Core.Kvm;
using DeskDashboard.Core.PcControl;
using DeskDashboard.Core.UI;
using DeskDashboard.Widgets.PcControls;
using Microsoft.Extensions.Time.Testing;

namespace DeskDashboard.Widgets.Tests;

public sealed class PcControlsTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 25, 15, 0, 0, TimeSpan.Zero);

    private static MachineStateDto M(string id, int port, bool online = true, MachinePowerState power = MachinePowerState.Awake) =>
        new(id, char.ToUpperInvariant(id[0]) + id[1..], "", port, online, online ? power : power == MachinePowerState.Asleep ? power : MachinePowerState.Offline,
            false, false, Now, ReportReason.Heartbeat, "0.1.0", online ? AgentConnection.Hub : AgentConnection.None);

    private static KvmStateDto Kvm(string selected, bool workOnline = true, MachinePowerState workPower = MachinePowerState.Awake) =>
        new(selected, SelectionConfidence.Confirmed, null, [M("home", 1), M("work", 2, workOnline, workPower)], Now);

    private sealed class FakeKvm(KvmStateDto s) : IKvmState
    {
        public KvmStateDto Current { get; private set; } = s;
        public event EventHandler<KvmStateDto>? Changed;
        public void Set(KvmStateDto s) { Current = s; Changed?.Invoke(this, s); }
    }

    private sealed class FakePc(FakeKvm kvm) : IPcControl
    {
        public Dictionary<string, PcControlSnapshot> Snapshots { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> Sent { get; } = [];
        public CommandResult Result { get; set; } = CommandResult.Done;
        public string? DefaultTarget => kvm.Current.SelectedMachineId;
        public event EventHandler<string>? Changed;

        public PcControlSnapshot Get(string machineId) => Snapshots.GetValueOrDefault(machineId) ?? new(machineId, null, []);
        public string? IconPath(string hash) => null;
        public void Push(string id, AudioStateDto? audio, params LauncherDto[] launchers) { Snapshots[id] = new(id, audio, launchers); Changed?.Invoke(this, id); }

        private Task<CommandResult> Log(string what) { lock (Sent) Sent.Add(what); return Task.FromResult(Result); }
        public Task<CommandResult> SetVolumeAsync(string? m, int v, CancellationToken ct = default) => Log($"{m ?? DefaultTarget} volume {v}");
        public Task<CommandResult> StepVolumeAsync(string? m, int d, CancellationToken ct = default) => Log($"{m ?? DefaultTarget} step {d}");
        public Task<CommandResult> SetMuteAsync(string? m, bool muted, CancellationToken ct = default) => Log($"{m ?? DefaultTarget} mute {muted}");
        public Task<CommandResult> ToggleMuteAsync(string? m, CancellationToken ct = default) => Log($"{m ?? DefaultTarget} toggle");
        public Task<CommandResult> LaunchAsync(string? m, string id, CancellationToken ct = default) => Log($"{m ?? DefaultTarget} launch {id}");
        public Task<CommandResult> InvokeButtonAsync(string? m, string p, string b, CancellationToken ct = default) => Log($"{m ?? DefaultTarget} panel {p}/{b}");
        public Task<CommandResult> OpenSlackAsync(string m, string? id, CancellationToken ct = default) => Task.FromResult(CommandResult.Done);
        public Task<CommandResult> JoinMeetingAsync(string machineId, string eventId, CancellationToken ct = default) => Task.FromResult(CommandResult.Done);
        public Task SlackSeenAsync() => Task.CompletedTask;
    }

    private static LauncherDto L(string id, bool onPanel = true) => new(id, id.ToUpperInvariant(), null, onPanel);

    private static (PcControlsWidgetViewModel Vm, FakeKvm Kvm, FakePc Pc, FakeTimeProvider Time, OverlayService Overlay) Create(KvmStateDto? state = null)
    {
        var kvm = new FakeKvm(state ?? Kvm("work"));
        var pc = new FakePc(kvm);
        pc.Snapshots["work"] = new("work", new AudioStateDto(42, false, "Speakers"), [L("zoom"), L("vscode")]);
        pc.Snapshots["home"] = new("home", new AudioStateDto(20, true, "Headset"), [L("steam")]);
        var time = new FakeTimeProvider(Now);
        var overlay = new OverlayService();
        var vm = new PcControlsWidgetViewModel(new PcControlsOptions(), pc, kvm, overlay, time);
        return (vm, kvm, pc, time, overlay);
    }

    private static void Pump()
    {
        for (var i = 0; i < 5; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
    }

    [AvaloniaFact]
    public void Shows_the_selected_PC_and_follows_a_KVM_switch()
    {
        var (vm, kvm, _, _, _) = Create();
        Assert.Equal("WORK", vm.MachineName);
        Assert.False(vm.HomeAccent);
        Assert.Equal(42, vm.Volume);
        Assert.Equal(["ZOOM", "VSCODE"], vm.Tiles.Select(t => t.Name));

        kvm.Set(Kvm("home"));
        Assert.Equal("HOME", vm.MachineName);
        Assert.True(vm.Muted);
        Assert.Equal(["STEAM"], vm.Tiles.Select(t => t.Name));
    }

    [AvaloniaFact]
    public void Long_press_on_the_name_targets_the_other_PC_until_tapped_or_the_KVM_switches()
    {
        var (vm, kvm, _, _, _) = Create();

        vm.OnLongPress(new Point(100, 200)); // below the header: nothing
        Assert.Equal("work", vm.Target);

        vm.OnLongPress(new Point(100, 20));
        Assert.Equal("home", vm.Target);
        Assert.True(vm.IsTargetingOther);
        Assert.Contains("without switching", vm.Subtitle);

        vm.OnTap(new Point(100, 20));
        Assert.Equal("work", vm.Target);

        vm.OnLongPress(new Point(100, 20));
        kvm.Set(Kvm("home"));
        kvm.Set(Kvm("work")); // a real switch: follow it again
        Assert.Equal("work", vm.Target);
        Assert.False(vm.IsTargetingOther);
    }

    [AvaloniaFact]
    public void The_override_lapses_after_30_seconds_without_a_command()
    {
        var (vm, _, _, time, _) = Create();
        vm.OnLongPress(new Point(100, 20));

        time.Advance(TimeSpan.FromSeconds(31));
        Pump();
        Assert.Equal("work", vm.Target);
    }

    [AvaloniaFact]
    public void An_asleep_or_offline_PC_dims_the_controls_and_says_why()
    {
        var (vm, kvm, _, _, _) = Create(Kvm("work", workOnline: false, workPower: MachinePowerState.Asleep));
        Assert.False(vm.Available);
        Assert.Equal("Work is asleep · controls unavailable", vm.Reason);

        kvm.Set(Kvm("work", workOnline: false));
        Assert.Equal("Work is offline · controls unavailable", vm.Reason);
        Assert.NotEmpty(vm.Tiles); // still laid out, just disabled
    }

    [AvaloniaFact]
    public void Volume_and_mute_commands_go_to_the_target_optimistically()
    {
        var (vm, _, pc, _, _) = Create();

        vm.StepUpCommand.Execute(null);
        Assert.Equal(47, vm.Volume);
        vm.ToggleMuteCommand.Execute(null);
        Assert.True(vm.Muted);
        Pump();

        Assert.Equal(["work step 5", "work toggle"], pc.Sent);
    }

    [AvaloniaFact]
    public void Slider_sends_at_most_every_100_ms_and_always_the_final_value()
    {
        var (vm, _, pc, time, _) = Create();

        vm.OnSliderDragged(50, final: false); // sent at once
        vm.OnSliderDragged(55, final: false); // waits
        vm.OnSliderDragged(60, final: false); // replaces 55
        time.Advance(TimeSpan.FromMilliseconds(110));
        Pump();
        vm.OnSliderDragged(70, final: true);  // the release: at once
        Pump();

        Assert.Equal(["work volume 50", "work volume 60", "work volume 70"], pc.Sent);
        Assert.Equal(70, vm.Volume);
    }

    [AvaloniaFact]
    public void The_PCs_echo_doesnt_move_the_slider_mid_drag()
    {
        var (vm, _, pc, time, _) = Create();
        vm.OnSliderDragged(80, final: false);
        pc.Push("work", new AudioStateDto(50, false, "Speakers"), L("zoom")); // a stale echo
        Assert.Equal(80, vm.Volume);

        time.Advance(TimeSpan.FromSeconds(1));
        pc.Push("work", new AudioStateDto(80, false, "Speakers"), L("zoom"));
        Assert.Equal(80, vm.Volume);
    }

    [AvaloniaFact]
    public async Task Launch_shows_a_badge_for_a_moment()
    {
        var (vm, _, pc, time, _) = Create();
        var tile = vm.Tiles[0];

        var run = vm.LaunchCommand.ExecuteAsync(tile);
        Pump();
        Assert.True(tile.IsOk);
        time.Advance(TimeSpan.FromSeconds(2));
        await run;
        Pump();
        Assert.False(tile.IsOk);

        pc.Result = new CommandResult(CommandOutcome.NotFound, "nope");
        var fail = vm.LaunchCommand.ExecuteAsync(vm.Tiles[1]);
        Pump();
        Assert.True(vm.Tiles[1].IsFail);
        time.Advance(TimeSpan.FromSeconds(2));
        await fail;
    }

    [AvaloniaFact]
    public void Tiles_fit_the_width_and_More_holds_the_rest()
    {
        var (vm, _, pc, _, overlay) = Create();
        pc.Push("work", new AudioStateDto(42, false, null), L("a"), L("b"), L("c"), L("d"), L("e", onPanel: false));

        vm.TileCapacity = 10;
        Assert.Equal(4, vm.Tiles.Count); // "e" is More-only
        Assert.True(vm.HasMore);

        pc.Push("work", new AudioStateDto(42, false, null), L("a"), L("b"), L("c"));
        Assert.Equal(3, vm.Tiles.Count);
        Assert.False(vm.HasMore); // everything fits

        vm.TileCapacity = 2;
        Assert.Equal(["A"], vm.Tiles.Select(t => t.Name)); // one tile + More
        Assert.True(vm.HasMore);

        vm.OpenMoreCommand.Execute(null);
        var more = Assert.IsType<MoreLaunchersViewModel>(overlay.Current);
        Assert.Equal(3, more.Tiles.Count);
    }

    [AvaloniaFact]
    public void Unknown_volume_shows_a_dash_not_another_PCs_number()
    {
        var (vm, _, pc, _, _) = Create();
        pc.Push("work", null, L("zoom"));

        Assert.Equal("–", vm.VolumeText);
        Assert.Null(vm.EmptyHint);
        pc.Push("work", null);
        Assert.Contains("Launchers & Panels", vm.EmptyHint);
        Assert.False(vm.VolumeEnabled);
        Assert.Equal(0, vm.Volume);
    }
}
