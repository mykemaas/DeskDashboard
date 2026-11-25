using System.Globalization;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DeskDashboard.Core.Diagnostics;

public enum PiHealthLevel { Ok, Warn, Danger }

/// <summary>What the panel's health badge shows: nothing when <see cref="PiHealthLevel.Ok"/>.</summary>
public sealed record PiHealth(PiHealthLevel Level, string Badge, string Detail)
{
    public static readonly PiHealth Ok = new(PiHealthLevel.Ok, "", "Fine");

    /// <summary>
    /// The badge only shows what's wrong <i>now</i>: under-voltage or ≥ <see cref="HotCelsius"/> (danger), throttling
    /// (warn). Sticky "since boot" flags are for the info sheet and the Status page. Time sync has its own indicator.
    /// </summary>
    public static PiHealth From(SystemSnapshot s)
    {
        if (s.Throttle?.UnderVoltageNow == true)
            return new(PiHealthLevel.Danger, "UNDER-VOLTAGE", "The Pi's supply voltage is too low right now");
        if (s.CpuTemperature is { } t && t >= HotCelsius)
            return new(PiHealthLevel.Danger, $"HOT {t.ToString("0", CultureInfo.InvariantCulture)} °C", "The Pi's CPU is very hot");
        if (s.Throttle?.ThrottledNow == true)
            return new(PiHealthLevel.Warn, "THROTTLED", "The Pi is slowing itself down (heat or power)");
        return Ok;
    }

    public const double HotCelsius = 80;
}

/// <summary>Reads the Pi's state every 30 s for the panel's health badge (plan/04-widgets.md § Pi health).</summary>
public sealed class PiHealthMonitor(ISystemStatus system, TimeProvider? time = null, ILogger<PiHealthMonitor>? logger = null)
    : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ILogger _logger = logger ?? (ILogger)NullLogger.Instance;
    private volatile PiHealth _current = PiHealth.Ok;

    public PiHealth Current => _current;

    /// <summary>Raised on a background thread when the health changes.</summary>
    public event EventHandler<PiHealth>? Changed;

    /// <summary>Reads once now (also called by the loop).</summary>
    public void Check()
    {
        PiHealth next;
        try
        {
            next = PiHealth.From(system.Read());
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Reading the Pi's health failed");
            return;
        }
        if (next == _current) return;
        _current = next;
        if (next.Level == PiHealthLevel.Ok) _logger.LogInformation("Pi health: fine again");
        else _logger.LogWarning("Pi health: {Badge} ({Detail})", next.Badge, next.Detail);
        Changed?.Invoke(this, next);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, _time);
        do
        {
            Check();
        } while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }
}
