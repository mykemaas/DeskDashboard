using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DeskDashboard.Core.Diagnostics;

/// <summary>Where the watchdog pings go (systemd's <c>WATCHDOG=1</c> on the Pi).</summary>
public interface IWatchdogNotifier
{
    /// <summary>False when nothing is watching (not under systemd, or no <c>WatchdogSec</c>): the service then does nothing.</summary>
    bool Enabled { get; }

    /// <summary>How often to ping: half of systemd's <c>WatchdogSec</c>.</summary>
    TimeSpan Interval { get; }

    void Ping();
}

/// <summary>One thing that must be alive for the panel to work. Returns null when fine, else why not.</summary>
public interface ILivenessProbe
{
    Task<string?> CheckAsync(TimeSpan timeout, CancellationToken ct);
}

/// <summary>
/// Pings the systemd watchdog only while every probe passes (Phase 7.2): the UI thread answers, and, while the screen
/// is on, frames are being rendered. A hang stops the pings, and systemd restarts the app after <c>WatchdogSec</c>.
/// Withheld pings are logged with the reason, so the journal says why the restart happened.
/// </summary>
public sealed class WatchdogService(
    IWatchdogNotifier notifier,
    IEnumerable<ILivenessProbe> probes,
    TimeProvider? time = null,
    ILogger<WatchdogService>? logger = null) : BackgroundService
{
    public static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(5);
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ILogger _logger = logger ?? (ILogger)NullLogger.Instance;
    private readonly ILivenessProbe[] _probes = probes.ToArray();

    /// <summary>One round: probe everything, ping if all pass. Returns the failures (empty = pinged).</summary>
    public async Task<IReadOnlyList<string>> CheckAsync(CancellationToken ct)
    {
        var results = await Task.WhenAll(_probes.Select(async p =>
        {
            try { return await p.CheckAsync(ProbeTimeout, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { return $"{p.GetType().Name} threw {ex.GetType().Name}: {ex.Message}"; }
        })).ConfigureAwait(false);
        var failures = results.Where(r => r is not null).Select(r => r!).ToList();
        if (failures.Count == 0) notifier.Ping();
        else _logger.LogError("Watchdog ping withheld: {Reasons}", string.Join("; ", failures));
        return failures;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!notifier.Enabled) return;
        _logger.LogInformation("Watchdog on: checking every {Seconds:0} s", notifier.Interval.TotalSeconds);
        using var timer = new PeriodicTimer(notifier.Interval, _time);
        do
        {
            await CheckAsync(stoppingToken).ConfigureAwait(false);
        } while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }
}
