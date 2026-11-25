using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeskDashboard.Contracts;
using DeskDashboard.Core.Kvm;
using DeskDashboard.Core.Widgets;

namespace DeskDashboard.Widgets.Kvm;

/// <summary>One PC's row in the diagnostics overlay.</summary>
public sealed record KvmDiagnosticsRow(
    string Name,
    bool HomeAccent,
    string Power,
    string DotKey,
    string LastReport,
    string Agent,
    string Input,
    string Connection);

/// <summary>
/// Long-press on the KVM widget (plan/04-widgets.md § KVM, Touch): each PC's last report, power state, agent version,
/// keyboard and mouse flags and connection, for diagnosing the agents, plus "Press the KVM button once" (two-tap
/// confirm) to resync by hand. Report ages tick every second.
/// </summary>
public sealed partial class KvmDiagnosticsViewModel : WidgetViewModel
{
    internal static readonly TimeSpan ConfirmWindow = TimeSpan.FromSeconds(3);
    private const string PulseIdle = "Press KVM button once";
    private const string PulseArmed = "Tap again to press it";

    private readonly IKvmState _state;
    private readonly IKvmSwitch? _switch;
    private readonly TimeProvider _time;
    private readonly ITimer _tick;
    private readonly ITimer _disarm;

    public KvmDiagnosticsViewModel(IKvmState state, IKvmSwitch? kvmSwitch, TimeProvider time)
    {
        _state = state;
        _switch = kvmSwitch;
        _time = time;
        _state.Changed += OnChanged;
        _tick = time.CreateTimer(_ => OnUi(Refresh), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        _disarm = time.CreateTimer(_ => OnUi(() => PulseLabel = PulseIdle), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        CanPulse = kvmSwitch is not null;
        Refresh();
        Status = WidgetStatus.Ok;
    }

    [ObservableProperty] public partial string Selection { get; private set; } = "";
    [ObservableProperty] public partial IReadOnlyList<KvmDiagnosticsRow> Rows { get; private set; } = [];
    [ObservableProperty] public partial string PulseLabel { get; private set; } = PulseIdle;
    [ObservableProperty] public partial string? PulseResult { get; private set; }

    public bool CanPulse { get; }

    public string SwitchKind => _switch is null ? "No switch" : _switch.IsHardware ? "GPIO button" : "Simulated (no hardware)";

    public bool IsPulseArmed => PulseLabel == PulseArmed;

    partial void OnPulseLabelChanged(string value) => OnPropertyChanged(nameof(IsPulseArmed));

    [RelayCommand]
    private async Task Pulse()
    {
        if (_switch is null) return;
        if (PulseLabel != PulseArmed)
        {
            PulseLabel = PulseArmed;
            _disarm.Change(ConfirmWindow, Timeout.InfiniteTimeSpan);
            return;
        }
        _disarm.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        PulseLabel = "Pressing…";
        var result = await _switch.PulseOnceAsync("panel diagnostics");
        PulseResult = result.Outcome == SwitchOutcome.Refused ? result.Message : "Pressed once. Watch which PC reports the keyboard.";
        PulseLabel = PulseIdle;
    }

    private void OnChanged(object? sender, KvmStateDto s) => OnUi(Refresh);

    internal void Refresh()
    {
        var s = _state.Current;
        var now = _time.GetUtcNow();
        var selected = s.Machines.FirstOrDefault(m => string.Equals(m.Id, s.SelectedMachineId, StringComparison.OrdinalIgnoreCase))?.DisplayName;
        Selection = s.Confidence switch
        {
            SelectionConfidence.Confirmed => $"{selected} has the keyboard and mouse (confirmed)",
            SelectionConfidence.Inferred => $"{selected} (inferred: the other PC reports them absent)",
            SelectionConfidence.Ambiguous => $"{selected}? Both PCs report the keyboard or mouse",
            _ => selected is null ? "Unknown: no PC reports the keyboard or mouse" : $"Unknown (last known: {selected})",
        };
        Rows = s.Machines.Select(m => new KvmDiagnosticsRow(
            m.DisplayName,
            m.Port != 2 && !string.Equals(m.Id, "work", StringComparison.OrdinalIgnoreCase),
            KvmButtonState.PowerWord(m.Power),
            KvmButtonState.PowerDotKey(m.Power),
            m.LastReportAt is { } at ? $"{Ago(now - at)} · {m.LastReason}" : "Never",
            m.AgentVersion is { } v ? $"Agent {v}" : "No agent yet",
            m.Online ? $"Keyboard {(m.KeyboardPresent ? "yes" : "no")} · mouse {(m.MousePresent ? "yes" : "no")}" : "–",
            m.Connection switch
            {
                AgentConnection.Hub => "Live connection",
                AgentConnection.Http => "HTTP reports",
                _ => "Not connected",
            })).ToList();
    }

    internal static string Ago(TimeSpan t) =>
        t.TotalSeconds < 1 ? "just now" :
        t.TotalSeconds < 60 ? $"{(int)t.TotalSeconds} s ago" :
        t.TotalMinutes < 60 ? $"{(int)t.TotalMinutes} min ago" :
        t.TotalHours < 24 ? $"{(int)t.TotalHours} h {t.Minutes} min ago" :
        $"{(int)t.TotalDays} d ago";

    public override ValueTask DisposeAsync()
    {
        _state.Changed -= OnChanged;
        _tick.Dispose();
        _disarm.Dispose();
        return base.DisposeAsync();
    }
}
