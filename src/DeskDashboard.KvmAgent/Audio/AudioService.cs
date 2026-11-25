using DeskDashboard.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DeskDashboard.KvmAgent.Audio;

/// <summary>
/// The Pi's volume commands, and pushes of the PC's volume back to it (plan/05-kvm-agent.md § Volume and mute).
/// Changes are coalesced to at most one push per <see cref="PushInterval"/> (~10/s while someone drags a slider or
/// holds a volume key), always ending with the latest state. No Win32 here: <see cref="IAudioEndpoint"/> is the seam.
/// </summary>
public sealed class AudioService : IDisposable
{
    public static readonly TimeSpan PushInterval = TimeSpan.FromMilliseconds(100);

    private readonly IAudioEndpoint _endpoint;
    private readonly Func<AudioStateDto, Task> _push;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly ITimer _pushTimer;
    private readonly Lock _gate = new();
    private bool _pending;
    private DateTimeOffset _lastPush = DateTimeOffset.MinValue;
    private AudioStateDto? _lastPushed;

    public AudioService(IAudioEndpoint endpoint, Func<AudioStateDto, Task> push, TimeProvider? time = null, ILogger? logger = null)
    {
        _endpoint = endpoint;
        _push = push;
        _time = time ?? TimeProvider.System;
        _logger = logger ?? NullLogger.Instance;
        _pushTimer = _time.CreateTimer(_ => _ = PushNowAsync(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _endpoint.Changed += (_, _) => SchedulePush();
    }

    public AudioStateDto Current => _endpoint.Read();

    public Task<CommandResult> SetVolumeAsync(int volume) =>
        Run(() => _endpoint.SetVolume(Math.Clamp(volume, 0, 100)));

    public Task<CommandResult> StepVolumeAsync(int delta) =>
        Run(() => _endpoint.SetVolume(Math.Clamp(_endpoint.Read().Volume + delta, 0, 100)));

    public Task<CommandResult> SetMuteAsync(bool muted) => Run(() => _endpoint.SetMute(muted));

    public Task<CommandResult> ToggleMuteAsync() => Run(() => _endpoint.SetMute(!_endpoint.Read().Muted));

    /// <summary>Sends the current state whatever it was (after the hub (re)connects).</summary>
    public Task PushNowAsync(bool force = false)
    {
        AudioStateDto state;
        lock (_gate)
        {
            _pending = false;
            _lastPush = _time.GetUtcNow();
            try { state = _endpoint.Read(); }
            catch (Exception ex) { _logger.LogWarning("Couldn't read the volume: {Error}", ex.Message); return Task.CompletedTask; }
            if (!force && state == _lastPushed) return Task.CompletedTask;
            _lastPushed = state;
        }
        return SafePush(state);
    }

    private async Task SafePush(AudioStateDto state)
    {
        try { await _push(state); }
        catch (Exception ex) { _logger.LogDebug("Audio push failed: {Error}", ex.Message); }
    }

    private void SchedulePush()
    {
        lock (_gate)
        {
            if (_pending) return; // a push is already scheduled; it reads the latest state when it fires
            var wait = _lastPush + PushInterval - _time.GetUtcNow();
            _pending = true;
            _pushTimer.Change(wait > TimeSpan.Zero ? wait : TimeSpan.Zero, Timeout.InfiniteTimeSpan);
        }
    }

    private Task<CommandResult> Run(Action action) => Task.Run(() =>
    {
        try
        {
            action();
            return CommandResult.Done;
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Volume command failed: {Error}", ex.Message);
            return new CommandResult(CommandOutcome.Failed, ex.Message);
        }
    });

    public void Dispose() => _pushTimer.Dispose();
}
