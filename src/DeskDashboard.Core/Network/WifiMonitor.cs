using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DeskDashboard.Core.Network;

/// <summary>
/// Watches the Wi-Fi link every <see cref="Interval"/> for the clock's "NO WI-FI" badge
/// (plan/phases/phase-10-wifi-recovery.md). The link counts as lost once Wi-Fi has been down for
/// <see cref="LostAfter"/> with no Ethernet link up: short blips while NetworkManager reconnects don't show.
/// </summary>
public sealed class WifiMonitor(IWifiControl wifi, TimeProvider? time = null, ILogger<WifiMonitor>? logger = null)
    : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan LostAfter = TimeSpan.FromSeconds(45);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ILogger _logger = logger ?? (ILogger)NullLogger.Instance;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DateTimeOffset? _downSince;
    private volatile WifiStatus _current = WifiStatus.Unknown;
    private volatile bool _isLost;

    public bool IsSupported => wifi.IsSupported;

    public WifiStatus Current => _current;

    /// <summary>Wi-Fi has been down for <see cref="LostAfter"/> and there's no wired link.</summary>
    public bool IsLost => _isLost;

    /// <summary>Raised on a background thread when the status or <see cref="IsLost"/> changes.</summary>
    public event EventHandler? Changed;

    /// <summary>Reads the status once now (the loop calls it; the Wi-Fi sheet calls it after a connect).</summary>
    public async Task CheckAsync(CancellationToken ct = default)
    {
        if (!wifi.IsSupported) return;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            WifiStatus status;
            try
            {
                status = await wifi.GetStatusAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Reading the Wi-Fi status failed");
                return;
            }
            if (status.State == WifiLinkState.Unknown) return; // couldn't ask: keep what we had

            var now = _time.GetUtcNow();
            if (status.IsConnected || status.WiredConnected) _downSince = null;
            else _downSince ??= now;
            var lost = _downSince is { } since && now - since >= LostAfter;

            var changed = status != _current || lost != _isLost;
            if (lost != _isLost)
            {
                if (lost) _logger.LogWarning("Wi-Fi lost: {State} since {Since:HH:mm:ss}", status.State, _downSince);
                else _logger.LogInformation("Wi-Fi back: {Ssid}", status.Ssid ?? (status.WiredConnected ? "wired" : "?"));
            }
            _current = status;
            _isLost = lost;
            if (changed) Changed?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            _gate.Release();
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!wifi.IsSupported) return;
        using var timer = new PeriodicTimer(Interval, _time);
        do
        {
            await CheckAsync(stoppingToken).ConfigureAwait(false);
        } while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    public override void Dispose()
    {
        _gate.Dispose();
        base.Dispose();
    }
}
