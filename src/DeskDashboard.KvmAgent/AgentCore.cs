using System.Reflection;
using DeskDashboard.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DeskDashboard.KvmAgent;

/// <summary>Where reports go: the hub with an HTTP fallback (3.8), or HTTP only.</summary>
public interface IReportSink
{
    /// <summary>True once the Pi accepted the report.</summary>
    Task<bool> SendAsync(KvmReport report, CancellationToken ct);
}

/// <summary>
/// The agent's behaviour without any Win32 (plan/05-kvm-agent.md § Behaviour), so it can be tested with fake time:
/// <list type="bullet">
/// <item>Startup: detect, send <see cref="ReportReason.Startup"/>.</item>
/// <item>USB change notification: debounce, detect, send <see cref="ReportReason.Change"/> if the presence changed.</item>
/// <item>Poll every <see cref="AgentOptions.PollSeconds"/>: the same, as a safety net for missed notifications.</item>
/// <item>Heartbeat every <see cref="AgentOptions.HeartbeatSeconds"/>: the current state.</item>
/// <item>Display on/off, suspend, resume, shutdown: a report with that reason (resume re-detects first).</item>
/// <item>A failed send keeps only the newest report and retries with backoff (no queue: only the latest state matters).</item>
/// </list>
/// Every report is the PC's whole state.
/// </summary>
public sealed class AgentCore : IAsyncDisposable
{
    private static readonly TimeSpan[] RetryDelays = [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30)];

    private readonly AgentOptions _options;
    private readonly IPresenceDetector _detector;
    private readonly IReportSink _sink;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private ITimer? _heartbeat;
    private ITimer? _poll;
    private ITimer? _debounce;
    private ITimer? _retry;
    private int _retryAttempt;
    private KvmReport? _pending;
    private Presence _presence = new(false, false, []);
    private bool _displayOn = true;
    private bool _started;

    public AgentCore(AgentOptions options, IPresenceDetector detector, IReportSink sink, TimeProvider? time = null, ILogger? logger = null)
    {
        _options = options;
        _detector = detector;
        _sink = sink;
        _time = time ?? TimeProvider.System;
        _logger = logger ?? NullLogger.Instance;
    }

    /// <summary>When this exe was built (UTC, from the BuildTime assembly metadata), or null.</summary>
    public static DateTimeOffset? BuildTime { get; } =
        typeof(AgentCore).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "BuildTime")?.Value is { } v
        && DateTimeOffset.TryParse(v, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var t) ? t : null;

    /// <summary>"0.1.0+f3f8f3b": the version plus the build's short commit, so the Pi can tell builds apart.</summary>
    public static string Version { get; } = DeskDashboard.Contracts.AgentVersion.Short(
        typeof(AgentCore).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);

    /// <summary>The presence last detected.</summary>
    public Presence Presence => _presence;

    public bool DisplayOn => _displayOn;

    /// <summary>True once <see cref="StartAsync"/> has detected and sent the first report.</summary>
    public bool Started => _started;

    /// <summary>The last report the Pi accepted, or null.</summary>
    public KvmReport? LastSent { get; private set; }

    /// <summary>True while the newest report hasn't reached the Pi.</summary>
    public bool Unsent => _pending is not null;

    /// <summary>Raised after every send attempt (the tray icon).</summary>
    public event EventHandler? StatusChanged;

    /// <summary>The KVM's keyboard or mouse just arrived on this PC (it was absent). Used to release stuck keys.</summary>
    public event EventHandler? InputArrived;

    public async Task StartAsync(CancellationToken ct = default)
    {
        _presence = await _detector.DetectAsync(ct);
        _started = true;
        await SendAsync(ReportReason.Startup, ct);
        var beat = TimeSpan.FromSeconds(_options.HeartbeatSeconds);
        var poll = TimeSpan.FromSeconds(_options.PollSeconds);
        _heartbeat = _time.CreateTimer(_ => Fire(() => SendAsync(ReportReason.Heartbeat, _stop.Token)), null, beat, beat);
        _poll = _time.CreateTimer(_ => Fire(() => DetectAndReportAsync(_stop.Token)), null, poll, poll);
    }

    /// <summary>A USB device arrived or left. Bursts (2 notifications within 0.4 s per switch, Phase 0.8) are debounced.</summary>
    public void OnDevicesChanged()
    {
        if (!_started) return;
        var wait = TimeSpan.FromMilliseconds(_options.DebounceMilliseconds);
        if (_debounce is null)
            _debounce = _time.CreateTimer(_ => Fire(() => DetectAndReportAsync(_stop.Token)), null, wait, Timeout.InfiniteTimeSpan);
        else
            _debounce.Change(wait, Timeout.InfiniteTimeSpan);
    }

    /// <summary>The console display turned on, off or dimmed (dimmed counts as on).</summary>
    public Task OnDisplayChangedAsync(bool on)
    {
        if (on == _displayOn) return Task.CompletedTask;
        _displayOn = on;
        return _started ? SendAsync(on ? ReportReason.DisplayOn : ReportReason.DisplayOff, _stop.Token) : Task.CompletedTask;
    }

    /// <summary>Going to sleep. Best effort: the network may already be going away.</summary>
    public Task OnSuspendAsync(CancellationToken ct) => _started ? SendAsync(ReportReason.Suspend, ct, retry: false) : Task.CompletedTask;

    /// <summary>Back from sleep: the KVM may have moved meanwhile, so detect again first.</summary>
    public async Task OnResumeAsync()
    {
        if (!_started) return;
        _displayOn = true;
        var before = _presence;
        _presence = await _detector.DetectAsync(_stop.Token);
        if (_presence.Any && !before.Any) InputArrived?.Invoke(this, EventArgs.Empty);
        await SendAsync(ReportReason.Resume, _stop.Token);
    }

    /// <summary>Signing out or shutting down. Best effort.</summary>
    public Task OnShutdownAsync(CancellationToken ct) => _started ? SendAsync(ReportReason.Shutdown, ct, retry: false) : Task.CompletedTask;

    /// <summary>Detects now and sends a report whatever changed (the tray's "Send test report", reconnects).</summary>
    public async Task ReportNowAsync(ReportReason reason, CancellationToken ct)
    {
        _presence = await _detector.DetectAsync(ct);
        await SendAsync(reason, ct);
    }

    private async Task DetectAndReportAsync(CancellationToken ct)
    {
        var now = await _detector.DetectAsync(ct);
        var changed = now.KeyboardPresent != _presence.KeyboardPresent || now.MousePresent != _presence.MousePresent;
        var arrived = now.Any && !_presence.Any;
        _presence = now;
        if (arrived) InputArrived?.Invoke(this, EventArgs.Empty);
        if (changed)
        {
            _logger.LogInformation("KVM input {State} ({Matched})", now.Any ? "present" : "absent", string.Join(", ", now.Matched));
            await SendAsync(ReportReason.Change, ct);
        }
    }

    internal KvmReport Build(ReportReason reason) => new(
        _options.MachineId,
        string.IsNullOrWhiteSpace(_options.DisplayName) ? _options.MachineId : _options.DisplayName,
        _presence.KeyboardPresent,
        _presence.MousePresent,
        _displayOn,
        _time.GetLocalNow(),
        reason,
        Version);

    private async Task SendAsync(ReportReason reason, CancellationToken ct, bool retry = true)
    {
        var report = Build(reason);
        await _gate.WaitAsync(ct);
        try
        {
            bool ok;
            try
            {
                ok = await _sink.SendAsync(report, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning("Report {Reason} failed: {Error}", reason, ex.Message);
                ok = false;
            }
            if (ok)
            {
                LastSent = report;
                _pending = null;
                _retryAttempt = 0;
                _retry?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                if (reason != ReportReason.Heartbeat) _logger.LogInformation("Sent {Reason}: input {Input}, display {Display}", reason, _presence.Any ? "present" : "absent", _displayOn ? "on" : "off");
            }
            else if (retry)
            {
                _pending = report;
                ScheduleRetry();
            }
        }
        finally
        {
            _gate.Release();
        }
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ScheduleRetry()
    {
        var delay = RetryDelays[Math.Min(_retryAttempt, RetryDelays.Length - 1)];
        _retryAttempt++;
        if (_retry is null)
            _retry = _time.CreateTimer(_ => Fire(RetryAsync), null, delay, Timeout.InfiniteTimeSpan);
        else
            _retry.Change(delay, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Re-sends the newest state (rebuilt now, so it's current) with the pending report's reason.</summary>
    private Task RetryAsync() => _pending is { } p ? SendAsync(p.Reason, _stop.Token) : Task.CompletedTask;

    private void Fire(Func<Task> work) => _ = Task.Run(async () =>
    {
        try { await work(); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _logger.LogError(ex, "Agent background work failed"); }
    });

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        foreach (var t in new[] { _heartbeat, _poll, _debounce, _retry }) t?.Dispose();
        _stop.Dispose();
    }
}
