using DeskDashboard.Contracts;
using DeskDashboard.Core.ContextPanels;
using DeskDashboard.Core.Kvm;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace DeskDashboard.Core.Screen;

public enum ScreenState
{
    /// <summary>A PC is awake (or something keeps the screen on).</summary>
    On,

    /// <summary>Every PC is idle; the screen turns off at <see cref="ScreenStatus.OffAt"/> unless one wakes.</summary>
    Grace,

    /// <summary>Dark.</summary>
    Off,

    /// <summary>Tapped (or woken by a context panel) while every PC is idle; off again at <see cref="ScreenStatus.OffAt"/>.</summary>
    TouchWake,
}

public enum ScreenOverride
{
    None,

    /// <summary>Never off until cleared. Not persisted: a restart clears it.</summary>
    KeepOn,

    /// <summary>Off now, until a PC wakes or the screen is tapped.</summary>
    OffNow,
}

/// <summary>The screen's state, for the panel (countdown toast, tap catcher) and the admin Screen page.</summary>
public sealed record ScreenStatus(ScreenState State, ScreenOverride Override, DateTimeOffset? OffAt, string Reason)
{
    public bool IsOn => State != ScreenState.Off;
}

/// <summary>
/// Turns the panel off when nobody is at the desk (plan/04-widgets.md § Screen power): when every configured PC is
/// asleep, offline, or (optionally) has its display off for <see cref="ScreenOptions.OffGraceSeconds"/>. Any PC waking
/// turns it on at once; a tap on the dark screen wakes it for <see cref="ScreenOptions.TouchWakeSeconds"/>.
/// </summary>
public sealed class ScreenPowerService : IDisposable
{
    private readonly IKvmState _kvm;
    private readonly ContextPanelState? _panels;
    private readonly IScreenPower _power;
    private readonly IOptionsMonitor<ScreenOptions> _options;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private readonly ITimer _timer;
    private readonly IDisposable? _onOptions;
    private ScreenState _state = ScreenState.On;
    private ScreenOverride _override;
    private DateTimeOffset? _deadline;
    private HashSet<string> _awakeAtOffNow = [];
    private ScreenStatus _current;
    private Task _powerChain = Task.CompletedTask;
    private bool _disposed;

    public ScreenPowerService(
        IKvmState kvm,
        IScreenPower power,
        IOptionsMonitor<ScreenOptions> options,
        ContextPanelState? panels = null,
        TimeProvider? time = null,
        ILogger<ScreenPowerService>? logger = null)
    {
        _kvm = kvm;
        _power = power;
        _options = options;
        _panels = panels;
        _time = time ?? TimeProvider.System;
        _logger = logger ?? (ILogger)NullLogger.Instance;
        _timer = _time.CreateTimer(_ => Update(null), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        lock (_gate)
        {
            Evaluate(_kvm.Current);
            _current = Snapshot(_kvm.Current);
        }
        _kvm.Changed += OnKvmChanged;
        if (_panels is not null) _panels.Changed += OnPanelChanged;
        _onOptions = _options.OnChange(_ => Update(null));
    }

    public ScreenStatus Current
    {
        get { lock (_gate) return _current; }
    }

    /// <summary>The method in use ("DPMS", "Black overlay", "None").</summary>
    public string MethodName => _power.Name;

    /// <summary>Raised (on any thread) when the state, the override or the off time changes.</summary>
    public event EventHandler<ScreenStatus>? Changed;

    /// <summary>
    /// A touch anywhere on the panel. Returns true if the screen was off: the touch woke it and must go no further.
    /// During the grace period it restarts the countdown; during a touch-wake it extends it.
    /// </summary>
    public bool NoteTouch()
    {
        var swallowed = false;
        Update(() =>
        {
            var now = _time.GetUtcNow();
            switch (_state)
            {
                case ScreenState.Off:
                    swallowed = true;
                    _override = ScreenOverride.None;
                    _state = ScreenState.TouchWake;
                    _deadline = now + TouchWake;
                    break;
                case ScreenState.Grace:
                    _deadline = now + Grace;
                    break;
                case ScreenState.TouchWake:
                    _deadline = now + TouchWake;
                    break;
            }
        });
        return swallowed;
    }

    /// <summary>Something worth seeing arrived (a context panel) or the admin site asked: on, as if tapped.</summary>
    public void Wake(string reason)
    {
        Update(() =>
        {
            if (_override == ScreenOverride.OffNow) _override = ScreenOverride.None;
            if (_state is ScreenState.Off or ScreenState.Grace or ScreenState.TouchWake)
            {
                _state = ScreenState.TouchWake;
                _deadline = _time.GetUtcNow() + TouchWake;
            }
        });
        _logger.LogInformation("Screen woken: {Reason}", reason);
    }

    /// <summary>Off now (info sheet, admin site), until a PC wakes or the screen is tapped.</summary>
    public void TurnOffNow()
    {
        Update(() =>
        {
            _override = ScreenOverride.OffNow;
            _awakeAtOffNow = AwakeMachines(_kvm.Current);
            _state = ScreenState.Off;
            _deadline = null;
        });
        _logger.LogInformation("Screen off now (manual)");
    }

    /// <summary>Keep the screen on whatever the PCs do (true), or go back to the normal rules (false).</summary>
    public void SetKeepOn(bool keepOn)
    {
        Update(() =>
        {
            if (keepOn) _override = ScreenOverride.KeepOn;
            else if (_override == ScreenOverride.KeepOn) _override = ScreenOverride.None;
        });
        _logger.LogInformation("Screen keep-on {State}", keepOn ? "set" : "cleared");
    }

    private TimeSpan Grace => TimeSpan.FromSeconds(_options.CurrentValue.OffGraceSeconds);
    private TimeSpan TouchWake => TimeSpan.FromSeconds(_options.CurrentValue.TouchWakeSeconds);

    private void OnKvmChanged(object? sender, KvmStateDto e) => Update(null);

    private void OnPanelChanged(object? sender, string machineId)
    {
        if (_panels?.Get(machineId) is null) return;
        var selected = _kvm.Current.SelectedMachineId;
        if (selected is null || string.Equals(selected, machineId, StringComparison.OrdinalIgnoreCase))
            Wake($"context panel on {machineId}");
    }

    private void Update(Action? mutate)
    {
        ScreenStatus? changed = null;
        bool? powerOn = null;
        lock (_gate)
        {
            if (_disposed) return;
            var wasOn = _current.IsOn;
            mutate?.Invoke();
            var kvm = _kvm.Current;
            Evaluate(kvm);
            var next = Snapshot(kvm);
            if (next != _current)
            {
                changed = next;
                if (next.IsOn != wasOn) powerOn = next.IsOn;
                if (next.State != _current.State)
                    _logger.LogInformation("Screen {State}: {Reason}", next.State, next.Reason);
            }
            _current = next;
            if (powerOn is { } on)
                // In order, and inline when nothing is pending (implementations return quickly; see IScreenPower).
                _powerChain = _powerChain.ContinueWith(_ => SetPowerAsync(on), CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default).Unwrap();
        }
        if (changed is not null) Changed?.Invoke(this, changed);
    }

    private async Task SetPowerAsync(bool on)
    {
        try
        {
            await _power.SetOnAsync(on);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Turning the screen {State} failed ({Method})", on ? "on" : "off", _power.Name);
        }
    }

    /// <summary>Applies the rules for the current moment and sets the timer. Called under the lock.</summary>
    private void Evaluate(KvmStateDto kvm)
    {
        Apply(kvm);
        Reschedule();
    }

    private void Apply(KvmStateDto kvm)
    {
        var now = _time.GetUtcNow();
        var options = _options.CurrentValue;

        if (options.Method == ScreenMethod.None || _override == ScreenOverride.KeepOn)
        {
            if (_override == ScreenOverride.OffNow) _override = ScreenOverride.None;
            SetState(ScreenState.On, null);
            return;
        }

        if (_override == ScreenOverride.OffNow)
        {
            var awake = AwakeMachines(kvm);
            if (!awake.IsSubsetOf(_awakeAtOffNow))
            {
                _override = ScreenOverride.None; // a PC woke up
            }
            else
            {
                _awakeAtOffNow.IntersectWith(awake); // a PC that goes idle and wakes again counts as waking
                SetState(ScreenState.Off, null);
                return;
            }
        }

        if (!AllIdle(kvm, options))
        {
            SetState(ScreenState.On, null);
            return;
        }

        switch (_state)
        {
            case ScreenState.On:
                SetState(ScreenState.Grace, now + Grace);
                break;
            case ScreenState.Grace or ScreenState.TouchWake when _deadline is { } d && now >= d:
                SetState(ScreenState.Off, null);
                break;
            case ScreenState.Grace or ScreenState.TouchWake when _deadline is null:
                SetState(ScreenState.Grace, now + Grace);
                break;
        }
    }

    private void SetState(ScreenState state, DateTimeOffset? deadline)
    {
        _state = state;
        _deadline = deadline;
    }

    /// <summary>Wakes the timer at the next deadline (grace or touch-wake ending). Called under the lock.</summary>
    private void Reschedule()
    {
        if (_state is ScreenState.On or ScreenState.Off) _deadline = null;
        var due = _deadline is { } d ? d - _time.GetUtcNow() : Timeout.InfiniteTimeSpan;
        if (due != Timeout.InfiniteTimeSpan && due < TimeSpan.Zero) due = TimeSpan.Zero;
        _timer.Change(due, Timeout.InfiniteTimeSpan);
    }

    private ScreenStatus Snapshot(KvmStateDto kvm) => new(_state, _override, _deadline, Reason(kvm));

    private string Reason(KvmStateDto kvm)
    {
        if (_options.CurrentValue.Method == ScreenMethod.None) return "Screen-off is turned off";
        if (_override == ScreenOverride.KeepOn) return "Kept on";
        if (_override == ScreenOverride.OffNow) return "Turned off by hand";
        var awake = kvm.Machines.Where(m => !IsIdle(m, _options.CurrentValue)).Select(m => m.DisplayName).ToList();
        if (kvm.Machines.Count == 0) return "No PCs configured";
        return _state switch
        {
            ScreenState.On => $"{string.Join(" and ", awake)} {(awake.Count == 1 ? "is" : "are")} awake",
            ScreenState.TouchWake => "Woken while every PC is idle",
            _ => "Every PC is asleep, off or offline",
        };
    }

    private static bool AllIdle(KvmStateDto kvm, ScreenOptions options) =>
        kvm.Machines.Count > 0 && kvm.Machines.All(m => IsIdle(m, options));

    private static bool IsIdle(MachineStateDto m, ScreenOptions options) => m.Power switch
    {
        MachinePowerState.Asleep or MachinePowerState.Offline => true,
        MachinePowerState.DisplayOff => options.TreatDisplayOffAsAsleep,
        _ => false,
    };

    private static HashSet<string> AwakeMachines(KvmStateDto kvm) =>
        kvm.Machines.Where(m => m.Power == MachinePowerState.Awake).Select(m => m.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

    public void Dispose()
    {
        lock (_gate) _disposed = true;
        _kvm.Changed -= OnKvmChanged;
        if (_panels is not null) _panels.Changed -= OnPanelChanged;
        _onOptions?.Dispose();
        _timer.Dispose();
    }
}
