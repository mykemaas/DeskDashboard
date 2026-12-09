using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using DeskDashboard.Core.Diagnostics;
using DeskDashboard.Core.Network;
using DeskDashboard.Core.Time;
using DeskDashboard.Core.UI;
using DeskDashboard.Core.Widgets;
using Microsoft.Extensions.Options;

namespace DeskDashboard.Widgets.Clock;

/// <summary>
/// The clock. Ticks on the next whole second (or minute, when seconds are hidden) with a one-shot timer that is
/// re-armed after every tick, so it never drifts and only redraws when the text changes.
/// </summary>
public sealed partial class ClockWidgetViewModel : WidgetViewModel
{
    // Fire just after the boundary, so the time we read is already the new second/minute.
    private static readonly TimeSpan Slack = TimeSpan.FromMilliseconds(15);

    private readonly ClockWidgetOptions _options;
    private readonly TimeProvider _time;
    private readonly ITimeSyncStatus _sync;
    private readonly TimeZoneInfo? _zone;
    private readonly ITimer _timer;
    private readonly IOverlayService? _overlay;
    private readonly ISystemStatus? _system;
    private readonly IAppControl? _app;
    private readonly IOptionsMonitor<ClockSettings>? _defaults;
    private readonly IDisposable? _defaultsChange;
    private readonly ITimeZoneService? _zones;
    private readonly DeskDashboard.Core.Screen.ScreenPowerService? _screen;
    private readonly DeskDashboard.Core.Screen.NightModeService? _night;
    private readonly PiHealthMonitor? _health;
    private readonly WifiMonitor? _wifiMonitor;
    private readonly IWifiControl? _wifi;
    private int _disposed;

    public ClockWidgetViewModel(
        ClockWidgetOptions options,
        ITimeSyncStatus sync,
        TimeProvider? time = null,
        IOverlayService? overlay = null,
        ISystemStatus? system = null,
        IAppControl? app = null,
        IOptionsMonitor<ClockSettings>? defaults = null,
        ITimeZoneService? zones = null,
        DeskDashboard.Core.Screen.ScreenPowerService? screen = null,
        DeskDashboard.Core.Screen.NightModeService? night = null,
        PiHealthMonitor? health = null,
        WifiMonitor? wifiMonitor = null,
        IWifiControl? wifi = null)
    {
        _wifi = wifi is { IsSupported: true } ? wifi : null;
        _wifiMonitor = wifiMonitor;
        if (_wifiMonitor is not null)
        {
            _wifiMonitor.Changed += OnWifiChanged;
            IsWifiLost = _wifiMonitor.IsLost;
        }
        _health = health;
        if (_health is not null)
        {
            _health.Changed += OnHealthChanged;
            ApplyHealth(_health.Current);
        }
        _screen = screen;
        _night = night;
        _defaults = defaults;
        _zones = zones;
        _overlay = overlay;
        _system = system;
        _app = app;
        _options = options;
        _sync = sync;
        _time = time ?? TimeProvider.System;
        _zone = ClockFormatter.FindTimeZone(options.TimeZone);
        ShowSeconds = options.ShowSeconds;
        Label = string.IsNullOrWhiteSpace(options.Label) ? null : options.Label.Trim().ToUpperInvariant();
        if (options.TimeZone is { Length: > 0 } && _zone is null)
            Label = $"{Label ?? "CLOCK"} · UNKNOWN ZONE '{options.TimeZone}'";

        _timer = _time.CreateTimer(_ => OnUi(Tick), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _sync.Changed += OnSyncChanged;
        Refresh();
        Status = WidgetStatus.Ok; // the clock always runs, even offline
        // Saving 12/24-hour or the date format on the admin site updates the clock at once.
        _defaultsChange = defaults?.OnChange(_ => OnUi(() =>
        {
            Refresh();
            OnPropertyChanged(nameof(ShowAmPm));
        }));
        if (_zones is not null) _zones.Changed += OnZoneChanged;
        Arm();
    }

    [ObservableProperty]
    public partial string Time { get; private set; } = "";

    [ObservableProperty]
    public partial string Seconds { get; private set; } = "";

    [ObservableProperty]
    public partial string AmPm { get; private set; } = "";

    [ObservableProperty]
    public partial string Date { get; private set; } = "";

    [ObservableProperty]
    public partial string? Label { get; private set; }

    [ObservableProperty]
    public partial bool IsNotSynced { get; private set; }

    [ObservableProperty]
    public partial bool ShowSeconds { get; private set; }

    /// <summary>The Pi health badge ("UNDER-VOLTAGE", "HOT 82 °C", "THROTTLED"), or empty when the Pi is fine.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHealthProblem))]
    public partial string HealthBadge { get; private set; } = "";

    [ObservableProperty]
    public partial bool HealthIsDanger { get; private set; }

    public bool HasHealthProblem => HealthBadge.Length > 0;

    /// <summary>Wi-Fi has been down a while (<see cref="WifiMonitor.IsLost"/>): the NO WI-FI badge shows, and a tap opens the Wi-Fi sheet.</summary>
    [ObservableProperty]
    public partial bool IsWifiLost { get; private set; }

    private void OnWifiChanged(object? sender, EventArgs e) => OnUi(() => IsWifiLost = _wifiMonitor?.IsLost == true);

    /// <summary>Opens the Wi-Fi sheet (from the info sheet's Wi-Fi row, or a tap while NO WI-FI shows).</summary>
    public void OpenWifi()
    {
        if (_overlay is null || _wifi is null) return;
        _overlay.Show(new DeskDashboard.Widgets.Wifi.WifiSheetViewModel(_wifi, _overlay, _wifiMonitor, _time));
    }

    private void OnHealthChanged(object? sender, PiHealth e) => OnUi(() => ApplyHealth(e));

    private void ApplyHealth(PiHealth h)
    {
        HealthBadge = h.Badge;
        HealthIsDanger = h.Level == PiHealthLevel.Danger;
    }

    /// <summary>The instance's own setting, else the global Clock section, else 12-hour.</summary>
    private bool Format24h => _options.Format24h ?? _defaults?.CurrentValue.Format24h ?? false;

    private string DateFormat => _options.DateFormat ?? _defaults?.CurrentValue.DateFormat ?? "dddd, MMM d";

    public bool ShowAmPm => !Format24h;

    public bool ShowDate => _options.ShowDate;

    public bool HasLabel => Label is not null;

    /// <summary>The time in the clock's zone right now.</summary>
    public DateTimeOffset Now
    {
        get
        {
            var utc = _time.GetUtcNow();
            return _zone is null ? TimeZoneInfo.ConvertTime(utc, _time.LocalTimeZone) : TimeZoneInfo.ConvertTime(utc, _zone);
        }
    }

    public override void OnTap(Point position)
    {
        if (IsWifiLost && _wifi is not null && _overlay is not null)
        {
            OpenWifi();
            return;
        }
        if (!_options.TapTogglesSeconds)
            return;
        ShowSeconds = !ShowSeconds;
        Refresh();
        Arm();
    }

    /// <summary>Long-press opens the info sheet: the admin URL and QR code, status, restart.</summary>
    public override void OnLongPress(Point position)
    {
        if (_overlay is null || _system is null)
            return;
        _overlay.Show(new InfoSheetViewModel(_system.Read(), _app, _time, _screen, _night,
            _wifiMonitor?.Current, _wifi is null ? null : OpenWifi));
    }

    private void Tick()
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;
        Refresh();
        Arm();
    }

    private void Refresh()
    {
        var text = ClockFormatter.Format(Now, Format24h, ShowSeconds, _options.ShowDate, DateFormat);
        Time = text.Time;
        Seconds = text.Seconds;
        AmPm = text.AmPm;
        Date = text.Date;
        IsNotSynced = !_sync.IsSynchronized;
        LastUpdated = _time.GetUtcNow();
    }

    private void Arm()
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;
        _timer.Change(ClockFormatter.DelayToNextBoundary(_time.GetUtcNow(), ShowSeconds) + Slack, Timeout.InfiniteTimeSpan);
    }

    // NTP sync can jump the clock by hours on a Pi with no RTC: redraw and re-align straight away.
    private void OnSyncChanged(object? sender, EventArgs e) => OnUi(Tick);

    /// <summary>The system zone changed (admin site): redraw now and re-arm on the new local boundary.</summary>
    private void OnZoneChanged(object? sender, EventArgs e) => OnUi(() =>
    {
        Refresh();
        Arm();
    });

    public override ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _sync.Changed -= OnSyncChanged;
            _timer.Dispose();
            _defaultsChange?.Dispose();
            if (_zones is not null) _zones.Changed -= OnZoneChanged;
            if (_health is not null) _health.Changed -= OnHealthChanged;
            if (_wifiMonitor is not null) _wifiMonitor.Changed -= OnWifiChanged;
        }
        return base.DisposeAsync();
    }
}
