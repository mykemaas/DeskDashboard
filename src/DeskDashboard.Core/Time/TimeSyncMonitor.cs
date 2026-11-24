using System.Diagnostics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DeskDashboard.Core.Time;

/// <summary>Whether the system clock has been synchronised by NTP. The Pi has no RTC, so it's wrong until then.</summary>
public interface ITimeSyncStatus
{
    bool IsSynchronized { get; }

    /// <summary>Raised on a background thread when <see cref="IsSynchronized"/> changes.</summary>
    event EventHandler? Changed;
}

/// <summary>Asks the OS whether the clock is synchronised. Null means "couldn't tell".</summary>
public interface ITimeSyncProbe
{
    Task<bool?> IsSynchronizedAsync(CancellationToken ct);
}

/// <summary>Windows and macOS (development): always synchronised.</summary>
public sealed class AlwaysSyncedProbe : ITimeSyncProbe
{
    public Task<bool?> IsSynchronizedAsync(CancellationToken ct) => Task.FromResult<bool?>(true);
}

/// <summary>Linux: <c>timedatectl show -p NTPSynchronized --value</c> prints <c>yes</c> or <c>no</c>.</summary>
public sealed class TimedatectlProbe(ILogger<TimedatectlProbe> logger) : ITimeSyncProbe
{
    public async Task<bool?> IsSynchronizedAsync(CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo("timedatectl", ["show", "-p", "NTPSynchronized", "--value"])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            using var process = Process.Start(psi);
            if (process is null)
                return null;
            var output = await process.StandardOutput.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct);
            return output.Trim() switch
            {
                "yes" => true,
                "no" => false,
                _ => null,
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogDebug(ex, "timedatectl failed");
            return null;
        }
    }
}

/// <summary>Polls the probe: every 10 s until synchronised, then every 5 minutes.</summary>
public sealed class TimeSyncMonitor(ITimeSyncProbe probe, ILogger<TimeSyncMonitor> logger, TimeProvider? time = null)
    : BackgroundService, ITimeSyncStatus
{
    private static readonly TimeSpan FastPoll = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan SlowPoll = TimeSpan.FromMinutes(5);
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private volatile bool _synced;

    public bool IsSynchronized => _synced;

    public event EventHandler? Changed;

    /// <summary>Checks once and raises <see cref="Changed"/> if the state changed.</summary>
    public async Task CheckAsync(CancellationToken ct)
    {
        var result = await probe.IsSynchronizedAsync(ct);
        if (result is not { } synced || synced == _synced)
            return;
        _synced = synced;
        logger.LogInformation("System clock synchronised: {Synced}", synced);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            await CheckAsync(stoppingToken);
            await Task.Delay(_synced ? SlowPoll : FastPoll, _time, stoppingToken);
        }
    }
}
