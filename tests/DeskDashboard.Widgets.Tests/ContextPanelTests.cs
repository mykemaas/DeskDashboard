using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using DeskDashboard.Contracts;
using DeskDashboard.Core.ContextPanels;
using DeskDashboard.Core.Kvm;
using DeskDashboard.Core.PcControl;
using DeskDashboard.Core.UI;
using DeskDashboard.Core.Widgets;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace DeskDashboard.Widgets.Tests;

public sealed class ContextPanelTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 25, 15, 0, 0, TimeSpan.Zero);

    private static MachineStateDto M(string id, int port) =>
        new(id, char.ToUpperInvariant(id[0]) + id[1..], "", port, true, MachinePowerState.Awake, false, false, Now, ReportReason.Heartbeat, "0.1.0", AgentConnection.Hub);

    private static KvmStateDto Kvm(string? selected, SelectionConfidence c = SelectionConfidence.Confirmed) =>
        new(selected, c, null, [M("home", 1), M("work", 2)], Now);

    private sealed class FakeKvm(KvmStateDto s) : IKvmState
    {
        public KvmStateDto Current { get; private set; } = s;
        public event EventHandler<KvmStateDto>? Changed;
        public void Set(KvmStateDto s) { Current = s; Changed?.Invoke(this, s); }
    }

    private sealed class FakePc : IPcControl
    {
        public List<string> Sent { get; } = [];
        public CommandResult Result { get; set; } = CommandResult.Done;
        public string? DefaultTarget => null;
        public event EventHandler<string>? Changed { add { } remove { } }
        public PcControlSnapshot Get(string machineId) => new(machineId, null, []);
        public string? IconPath(string hash) => null;
        private Task<CommandResult> No() => Task.FromResult(CommandResult.Done);
        public Task<CommandResult> SetVolumeAsync(string? m, int v, CancellationToken ct = default) => No();
        public Task<CommandResult> StepVolumeAsync(string? m, int d, CancellationToken ct = default) => No();
        public Task<CommandResult> SetMuteAsync(string? m, bool muted, CancellationToken ct = default) => No();
        public Task<CommandResult> ToggleMuteAsync(string? m, CancellationToken ct = default) => No();
        public Task<CommandResult> LaunchAsync(string? m, string id, CancellationToken ct = default) => No();
        public Task<CommandResult> InvokeButtonAsync(string? m, string p, string b, CancellationToken ct = default)
        {
            Sent.Add($"{m} {p}/{b}");
            return Task.FromResult(Result);
        }
        public Task<CommandResult> OpenSlackAsync(string m, string? id, CancellationToken ct = default) => Task.FromResult(CommandResult.Done);
        public Task<CommandResult> JoinMeetingAsync(string machineId, string eventId, CancellationToken ct = default) => Task.FromResult(CommandResult.Done);
        public Task SlackSeenAsync() => Task.CompletedTask;
    }

    private sealed class Options(ContextPanelOptions value) : IOptionsMonitor<ContextPanelOptions>
    {
        public ContextPanelOptions CurrentValue { get; set; } = value;
        public ContextPanelOptions Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<ContextPanelOptions, string?> listener) => null;
    }

    private sealed class DummyOverlay : WidgetViewModel;

    private static PanelButtonDto B(string id, bool confirm = false, PanelButtonStyle style = PanelButtonStyle.Default) =>
        new(id, char.ToUpperInvariant(id[0]) + id[1..], "mic-off", confirm, Style: style);

    private static readonly PanelProfileDto Zoom = new("zoom", "Zoom", [new PanelGroupDto("", [B("mute"), B("video"), B("leave", confirm: true, PanelButtonStyle.Danger)])]);

    private static readonly PanelProfileDto Sc2 = new("sc2", "SC2",
    [
        new PanelGroupDto("Combat", [B("god"), B("fog")]),
        new PanelGroupDto("Economy", [.. Enumerable.Range(1, 12).Select(i => B($"e{i}"))]),
    ], HeaderNote: "Cheats disable achievements");

    private static (ContextPanelViewModel Vm, ContextPanelState State, FakeKvm Kvm, FakePc Pc, OverlayService Overlay, Options Options, FakeTimeProvider Time) Create(
        ContextPanelOptions? options = null)
    {
        var state = new ContextPanelState();
        var kvm = new FakeKvm(Kvm("work"));
        var pc = new FakePc();
        var overlay = new OverlayService();
        var opts = new Options(options ?? new ContextPanelOptions());
        var time = new FakeTimeProvider(Now);
        return (new ContextPanelViewModel(state, kvm, pc, overlay, opts, time), state, kvm, pc, overlay, opts, time);
    }

    private static void Pump()
    {
        for (var i = 0; i < 5; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
    }

    [AvaloniaFact]
    public void Only_the_selected_PCs_profile_shows_and_it_follows_the_KVM()
    {
        var (vm, state, kvm, _, _, _, _) = Create();
        state.Set("home", new ActiveProfileDto(Sc2));
        Pump();
        Assert.Equal(ContextPanelMode.Hidden, vm.Mode); // Home has a profile, Work is selected

        state.Set("work", new ActiveProfileDto(Zoom));
        Pump();
        Assert.Equal(ContextPanelMode.Shown, vm.Mode);
        Assert.Equal("zoom", vm.ProfileId);
        Assert.Equal("Work", vm.MachineName);
        Assert.False(vm.HomeAccent);

        kvm.Set(Kvm("home"));
        Pump();
        Assert.Equal("sc2", vm.ProfileId); // SC2 replaces Zoom when the KVM switches
        Assert.True(vm.HomeAccent);

        kvm.Set(Kvm("work", SelectionConfidence.Unknown));
        Pump();
        Assert.Equal(ContextPanelMode.Hidden, vm.Mode); // nobody known to have the keyboard

        kvm.Set(Kvm("work"));
        state.Set("work", ActiveProfileDto.None);
        Pump();
        Assert.Equal(ContextPanelMode.Hidden, vm.Mode);
    }

    [AvaloniaFact]
    public void A_panel_arriving_closes_the_overlay()
    {
        var (vm, state, _, _, overlay, _, _) = Create();
        overlay.Show(new DummyOverlay());
        state.Set("work", new ActiveProfileDto(Zoom));
        Pump();
        Assert.True(vm.IsShown);
        Assert.Null(overlay.Current);
    }

    [AvaloniaFact]
    public void Minimise_restore_and_dismiss_until_the_profile_ends()
    {
        var (vm, state, _, _, _, _, _) = Create();
        state.Set("work", new ActiveProfileDto(Zoom));
        Pump();

        vm.Minimise();
        Assert.True(vm.IsMinimised);
        vm.Restore();
        Assert.True(vm.IsShown);

        vm.Dismiss();
        Assert.Equal(ContextPanelMode.Hidden, vm.Mode);
        state.Set("work", new ActiveProfileDto(Zoom with { Name = "Zoom" })); // the same profile again: stays dismissed
        Pump();
        Assert.Equal(ContextPanelMode.Hidden, vm.Mode);

        state.Set("work", ActiveProfileDto.None); // left the app…
        state.Set("work", new ActiveProfileDto(Zoom)); // …and came back
        Pump();
        Assert.True(vm.IsShown);
    }

    [AvaloniaFact]
    public void Settings_disable_panels_or_show_only_the_tab()
    {
        var (vm, state, _, _, _, options, _) = Create(new ContextPanelOptions { AutoShow = false, Width = ContextPanelWidth.Half });
        state.Set("work", new ActiveProfileDto(Zoom));
        Pump();
        Assert.True(vm.IsMinimised);
        Assert.Equal(ContextPanelWidth.Half, vm.Width);

        options.CurrentValue = new ContextPanelOptions { Enabled = false };
        vm.Refresh();
        Assert.Equal(ContextPanelMode.Hidden, vm.Mode);
    }

    [AvaloniaFact]
    public async Task Confirm_buttons_need_two_taps_within_two_seconds()
    {
        var (vm, state, _, pc, _, _, time) = Create();
        state.Set("work", new ActiveProfileDto(Zoom));
        Pump();
        var leave = vm.Tiles.Single(t => t.Id == "leave");
        Assert.True(leave.IsDanger);
        Assert.Equal("Tap again to leave", leave.ArmedText);

        await vm.TapAsync(leave);
        Assert.True(leave.Armed);
        Assert.Empty(pc.Sent);

        time.Advance(TimeSpan.FromSeconds(2.1)); // disarms
        Pump();
        Assert.False(leave.Armed);

        await vm.TapAsync(leave);
        await vm.TapAsync(leave);
        Assert.Equal(["work zoom/leave"], pc.Sent);
        Assert.True(leave.IsOk);
    }

    [AvaloniaFact]
    public async Task The_PCs_refusal_shows_a_warning_badge_for_a_moment()
    {
        var (vm, state, _, pc, _, _, time) = Create();
        state.Set("work", new ActiveProfileDto(Zoom));
        Pump();
        pc.Result = new CommandResult(CommandOutcome.NotForeground, "Zoom isn't in front.");
        var mute = vm.Tiles[0];

        await vm.TapAsync(mute);
        Assert.True(mute.IsFail);
        Assert.Equal(CommandOutcome.NotForeground, vm.LastResult!.Outcome);

        time.Advance(ContextPanelViewModel.BadgeTime);
        Pump();
        Assert.Equal(PanelTileBadge.None, mute.Badge);
    }

    [AvaloniaFact]
    public void Tabs_are_remembered_per_profile_and_big_groups_page()
    {
        var (vm, state, kvm, _, _, _, _) = Create();
        kvm.Set(Kvm("home"));
        state.Set("home", new ActiveProfileDto(Sc2));
        Pump();
        Assert.Equal(["Combat", "Economy"], vm.Tabs.Select(t => t.Name));
        Assert.Equal("Cheats disable achievements", vm.HeaderNote);
        Assert.Null(vm.Hint);

        vm.SelectTab(1);
        Assert.Equal(10, vm.Tiles.Count);
        Assert.Equal("1/2", vm.PageText);
        Assert.True(vm.TurnPage(1));
        Assert.Equal(["e11", "e12"], vm.Tiles.Select(t => t.Id));
        Assert.False(vm.TurnPage(1));

        state.Set("home", ActiveProfileDto.None);
        state.Set("home", new ActiveProfileDto(Sc2));
        Pump();
        Assert.True(vm.Tabs[1].Selected); // the last tab used
        Assert.Equal(0, vm.PageIndex);
    }

    [AvaloniaFact]
    public void Icons_resolve_to_resource_keys_emoji_or_nothing()
    {
        string? NoFile(string _) => null;
        Assert.Equal("IconMicOff", new ContextPanelTile(new PanelButtonDto("a", "A", "mic-off"), NoFile).IconKey);
        Assert.Equal("IconShare", new ContextPanelTile(new PanelButtonDto("a", "A", "screen"), NoFile).IconKey);
        Assert.Equal("🎮", new ContextPanelTile(new PanelButtonDto("a", "A", "🎮"), NoFile).IconText);
        var missing = new ContextPanelTile(new PanelButtonDto("a", "A", "png:0123456789abcdef"), NoFile);
        Assert.False(missing.HasBitmap);
        Assert.Null(missing.IconKey);
    }
}
