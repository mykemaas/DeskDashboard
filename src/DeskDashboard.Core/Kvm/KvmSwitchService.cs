using DeskDashboard.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace DeskDashboard.Core.Kvm;

/// <summary>Presses the KVM's button once (plan/09-kvm-control-hardware.md § Software).</summary>
public interface IKvmSwitchDriver
{
    /// <summary>"gpio17" or "fake", for logs and the admin site.</summary>
    string Name { get; }

    /// <summary>True when a real button is wired up.</summary>
    bool IsHardware { get; }

    Task PulseAsync(TimeSpan duration, CancellationToken ct);
}

public interface IKvmSwitch
{
    bool IsHardware { get; }

    /// <summary>Switches to <paramref name="machineId"/> and waits for an agent to confirm (closed loop).</summary>
    Task<SwitchResult> SelectAsync(string machineId, string requestedBy, CancellationToken ct = default);

    /// <summary>The hotkey: switches to the other PC (or presses once if the current one is unknown) and confirms.</summary>
    Task<SwitchResult> ToggleAsync(string requestedBy, CancellationToken ct = default);

    /// <summary>One press with no confirmation, to resync by hand.</summary>
    Task<SwitchResult> PulseOnceAsync(string requestedBy, CancellationToken ct = default);
}

/// <summary>
/// Closed-loop KVM switching (plan/09 § Closed-loop switching). The button only toggles, so: press, then wait up to
/// <see cref="KvmSwitchOptions.ConfirmSeconds"/> for the target to report the keyboard or mouse, or the previous PC to
/// report them gone. If the wrong PC is confirmed (the state was unknown), press once more after the lockout. Never more
/// than <see cref="KvmSwitchOptions.MaxPulses"/> presses per request, never two presses closer than
/// <see cref="KvmSwitchOptions.LockoutMilliseconds"/>, one request at a time (a second one is refused, not queued).
/// </summary>
public sealed class KvmSwitchService(
    IKvmSwitchDriver driver,
    KvmStateService state,
    IOptionsMonitor<KvmOptions> options,
    ILogger<KvmSwitchService>? logger = null,
    TimeProvider? time = null) : IKvmSwitch
{
    private readonly ILogger _logger = logger ?? (ILogger)NullLogger.Instance;
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly SemaphoreSlim _busy = new(1, 1);
    private DateTimeOffset _lastPulseAt = DateTimeOffset.MinValue;

    public bool IsHardware => driver.IsHardware;

    public Task<SwitchResult> SelectAsync(string machineId, string requestedBy, CancellationToken ct = default)
    {
        if (!state.IsKnown(machineId))
            return Task.FromResult(new SwitchResult(SwitchOutcome.Refused, machineId, 0, null, $"Unknown machine '{machineId}'."));
        return RunAsync(machineId, requestedBy, ct);
    }

    public Task<SwitchResult> ToggleAsync(string requestedBy, CancellationToken ct = default)
    {
        var s = state.Current;
        string? target = null;
        if (IsKnown(s) && s.Machines.Count == 2)
            target = s.Machines.First(m => !string.Equals(m.Id, s.SelectedMachineId, StringComparison.OrdinalIgnoreCase)).Id;
        return RunAsync(target, requestedBy, ct);
    }

    public async Task<SwitchResult> PulseOnceAsync(string requestedBy, CancellationToken ct = default)
    {
        if (!await _busy.WaitAsync(0, ct)) return Busy(null);
        try
        {
            await PulseAsync($"pulse once, requested by {requestedBy}", ct);
            return new SwitchResult(SwitchOutcome.Unconfirmed, null, 1, null, "Pressed the KVM button once.");
        }
        finally
        {
            _busy.Release();
        }
    }

    /// <param name="target">The PC to end on, or null for "whichever PC the press lands on" (toggle from unknown).</param>
    private async Task<SwitchResult> RunAsync(string? target, string requestedBy, CancellationToken ct)
    {
        if (!await _busy.WaitAsync(0, ct)) return Busy(target);
        try
        {
            var before = state.Current;
            if (target is not null && IsKnown(before) && Same(before.SelectedMachineId, target))
                return new SwitchResult(SwitchOutcome.AlreadySelected, target, 0, 0, null);

            var previous = IsKnown(before) ? before.SelectedMachineId : null;
            var settings = options.CurrentValue.Switch;
            var maxPulses = Math.Clamp(settings.MaxPulses, 1, 3);
            var confirmWindow = TimeSpan.FromSeconds(settings.ConfirmSeconds);
            state.SetSwitching(target);
            try
            {
                for (var pulses = 1; ; pulses++)
                {
                    // Subscribe before pressing, so a fast confirmation can't slip past.
                    var verdict = WaitForVerdictAsync(target, previous, confirmWindow, ct);
                    var pressedAt = await PulseAsync($"to {target ?? "the other PC"}, requested by {requestedBy} (press {pulses})", ct);
                    var (outcome, landedOn) = await verdict;
                    var ms = (_time.GetUtcNow() - pressedAt).TotalMilliseconds;

                    if (outcome == Verdict.Confirmed)
                    {
                        _logger.LogInformation("KVM switch to {Target} confirmed after {Ms:0} ms ({Pulses} press(es))", landedOn, ms, pulses);
                        return new SwitchResult(SwitchOutcome.Confirmed, landedOn, pulses, ms, null);
                    }
                    if (outcome == Verdict.WrongPc && pulses < maxPulses)
                    {
                        _logger.LogWarning("KVM landed on {Wrong}, not {Target}; pressing again", landedOn, target);
                        previous = landedOn;
                        continue;
                    }
                    var message = outcome == Verdict.WrongPc
                        ? $"Ended on {landedOn} after {pulses} presses."
                        : $"No confirmation within {settings.ConfirmSeconds} s.";
                    _logger.LogWarning("KVM switch to {Target} not confirmed: {Message}", target ?? "the other PC", message);
                    return new SwitchResult(SwitchOutcome.Unconfirmed, target, pulses, null, message);
                }
            }
            finally
            {
                state.SetSwitching(null);
            }
        }
        finally
        {
            _busy.Release();
        }
    }

    internal enum Verdict { Confirmed, WrongPc, TimedOut }

    /// <summary>Watches state changes after a press until it can tell where the KVM went, or the window closes.</summary>
    private async Task<(Verdict, string?)> WaitForVerdictAsync(string? target, string? previous, TimeSpan window, CancellationToken ct)
    {
        var done = new TaskCompletionSource<(Verdict, string?)>(TaskCreationOptions.RunContinuationsAsynchronously);

        void OnChanged(object? sender, KvmStateDto s)
        {
            if (Judge(s, target, previous) is { } result) done.TrySetResult(result);
        }

        state.Changed += OnChanged;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var delay = Task.Delay(window, _time, timeout.Token);
            var first = await Task.WhenAny(done.Task, delay);
            await timeout.CancelAsync();
            ct.ThrowIfCancellationRequested();
            return first == done.Task ? await done.Task : (Verdict.TimedOut, null);
        }
        finally
        {
            state.Changed -= OnChanged;
        }
    }

    /// <summary>Null while it can't tell yet.</summary>
    internal static (Verdict, string?)? Judge(KvmStateDto s, string? target, string? previous)
    {
        var selected = s.SelectedMachineId;
        if (s.Confidence is SelectionConfidence.Confirmed or SelectionConfidence.Inferred && selected is not null)
        {
            if (target is null) return Same(selected, previous) ? null : (Verdict.Confirmed, selected);
            if (Same(selected, target)) return (Verdict.Confirmed, target);
            if (s.Confidence == SelectionConfidence.Confirmed && !Same(selected, previous)) return (Verdict.WrongPc, selected);
        }
        // The previous PC lost the keyboard and mouse: with two PCs the KVM is on the other one, even if it's asleep and
        // can't say so itself.
        if (previous is not null && s.Machines.Count == 2 &&
            s.Machines.FirstOrDefault(m => Same(m.Id, previous)) is { Online: true, KeyboardPresent: false, MousePresent: false })
        {
            var other = s.Machines.First(m => !Same(m.Id, previous)).Id;
            return target is null || Same(other, target) ? (Verdict.Confirmed, other) : (Verdict.WrongPc, other);
        }
        return null;
    }

    private async Task<DateTimeOffset> PulseAsync(string why, CancellationToken ct)
    {
        var settings = options.CurrentValue.Switch;
        var wait = _lastPulseAt + TimeSpan.FromMilliseconds(settings.LockoutMilliseconds) - _time.GetUtcNow();
        if (wait > TimeSpan.Zero)
        {
            _logger.LogInformation("KVM lockout: waiting {Ms:0} ms before the next press", wait.TotalMilliseconds);
            await Task.Delay(wait, _time, ct);
        }
        var at = _time.GetUtcNow();
        _lastPulseAt = at;
        _logger.LogInformation("KVM button press ({Driver}, {Ms} ms): {Why}", driver.Name, settings.PulseMilliseconds, why);
        await driver.PulseAsync(TimeSpan.FromMilliseconds(settings.PulseMilliseconds), ct);
        return at;
    }

    private static bool IsKnown(KvmStateDto s) =>
        s.Confidence is SelectionConfidence.Confirmed or SelectionConfidence.Inferred && s.SelectedMachineId is not null;

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static SwitchResult Busy(string? target) =>
        new(SwitchOutcome.Refused, target, 0, null, "Another switch is in progress.");
}

/// <summary>
/// No hardware: logs each press. With <c>simulate</c> (Development), it also plays both agents 2.5 s later, as the
/// real PCs would after a press, so the panel's switching flow can be tried on the dev PC.
/// </summary>
public sealed class FakeKvmSwitchDriver(KvmStateService? state = null, bool simulate = false, TimeProvider? time = null) : IKvmSwitchDriver
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public string Name => simulate ? "fake (simulating agents)" : "fake";

    public bool IsHardware => false;

    public int Pulses { get; private set; }

    public async Task PulseAsync(TimeSpan duration, CancellationToken ct)
    {
        Pulses++;
        await Task.Delay(duration, _time, ct);
        if (!simulate || state is null) return;

        var s = state.Current;
        if (s.Machines.Count != 2) return;
        var from = s.SelectedMachineId ?? s.Machines[1].Id;
        var to = s.Machines.First(m => !string.Equals(m.Id, from, StringComparison.OrdinalIgnoreCase)).Id;
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(2.5), _time);
            state.Accept(Report(from, present: false), AgentConnection.Http);
            await Task.Delay(TimeSpan.FromMilliseconds(400), _time);
            state.Accept(Report(to, present: true), AgentConnection.Http);
        }, CancellationToken.None);
    }

    private KvmReport Report(string id, bool present) =>
        new(id, id, present, present, DisplayOn: true, _time.GetUtcNow(), ReportReason.Change, "simulated");
}
