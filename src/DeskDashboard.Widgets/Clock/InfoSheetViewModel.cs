using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeskDashboard.Core.Diagnostics;
using DeskDashboard.Core.Network;
using DeskDashboard.Core.Screen;
using DeskDashboard.Core.Widgets;

namespace DeskDashboard.Widgets.Clock;

/// <summary>
/// The on-panel info sheet, opened by a long-press on the clock (plan/10-web-admin.md § Touchscreen settings;
/// mockup DD.infoSheet): the admin URL as text and a QR code, a few status lines, and "Restart dashboard" with a
/// two-tap confirm; a Night mode switch (until the next automatic change) and Screen off (until a PC wakes or a tap);
/// and a Wi-Fi row that opens the Wi-Fi sheet (Phase 10).
/// </summary>
public sealed partial class InfoSheetViewModel : WidgetViewModel
{
    internal static readonly TimeSpan ConfirmWindow = TimeSpan.FromSeconds(3);
    private const string RestartIdle = "Restart dashboard";
    private const string RestartArmed = "Tap again to restart";

    private readonly IAppControl? _app;
    private readonly ITimer _disarm;
    private readonly ScreenPowerService? _screen;
    private readonly NightModeService? _night;
    private readonly Action? _openWifi;

    public InfoSheetViewModel(SystemSnapshot s, IAppControl? app, TimeProvider time,
        ScreenPowerService? screen = null, NightModeService? night = null, WifiStatus? wifi = null, Action? openWifi = null)
    {
        _openWifi = openWifi;
        WifiName = wifi switch
        {
            { IsConnected: true, Ssid: { } ssid } => ssid,
            { IsConnected: true } => "Connected",
            { State: WifiLinkState.Connecting } => "Connecting…",
            { State: WifiLinkState.Unknown } or null => "Choose a network",
            _ => "Not connected",
        };
        _app = app;
        _screen = screen;
        _night = night;
        if (_night is not null) _night.Changed += OnNightChanged;
        _disarm = time.CreateTimer(_ => OnUi(() => RestartLabel = RestartIdle), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        AdminUrl = s.AdminUrl;
        HostName = $"{s.HostName}.local";
        Address = s.IPv4 is { } ip ? $"http://{ip}" : "No network address";
        Version = s.Version;
        Uptime = FormatUptime(s.SystemUptime ?? s.AppUptime);
        CpuTemp = s.CpuTemperature is { } t
            ? $"{t.ToString("0", CultureInfo.InvariantCulture)} °C · {s.Throttle?.Summary ?? "throttling unknown"}"
            : "–";
        Wifi = s.WifiSignalDbm is { } dbm ? $"{dbm} dBm" : "–";
        TimeSync = s.TimeSynced ? "NTP synced" : "Not synced";
        TimeSynced = s.TimeSynced;
        Status = WidgetStatus.Ok;
    }

    public string AdminUrl { get; }
    public string HostName { get; }
    public string Address { get; }
    public string Version { get; }
    public string Uptime { get; }
    public string CpuTemp { get; }
    public string Wifi { get; }
    public string TimeSync { get; }
    public bool TimeSynced { get; }

    /// <summary>The Wi-Fi row's second line: the network's name, or "Not connected".</summary>
    public string WifiName { get; }

    public bool CanWifi => _openWifi is not null;

    /// <summary>Replaces this sheet with the Wi-Fi sheet.</summary>
    [RelayCommand]
    private void OpenWifi() => _openWifi?.Invoke();

    public bool CanNight => _night is not null;
    public bool CanScreenOff => _screen is not null;
    public bool IsNight => _night?.IsNight == true;

    private void OnNightChanged(object? sender, NightStatus e) => OnUi(() => OnPropertyChanged(nameof(IsNight)));

    [RelayCommand]
    private void ToggleNight() => _night?.Toggle();

    /// <summary>The screen layer closes this sheet and shows Home as the screen goes dark.</summary>
    [RelayCommand]
    private void ScreenOff() => _screen?.TurnOffNow();

    [ObservableProperty]
    public partial string RestartLabel { get; private set; } = RestartIdle;

    public bool IsRestartArmed => RestartLabel == RestartArmed;

    /// <summary>First tap arms it for 3 s; a second tap within that window restarts (design: two-tap confirm).</summary>
    [RelayCommand]
    private void Restart()
    {
        if (RestartLabel == RestartArmed)
        {
            _disarm.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            RestartLabel = "Restarting…";
            _app?.RestartApp();
            return;
        }
        RestartLabel = RestartArmed;
        _disarm.Change(ConfirmWindow, Timeout.InfiniteTimeSpan);
    }

    partial void OnRestartLabelChanged(string value) => OnPropertyChanged(nameof(IsRestartArmed));

    /// <summary>"6 d 4 h", "4 h 12 min", "12 min".</summary>
    internal static string FormatUptime(TimeSpan t) =>
        t.TotalDays >= 1 ? $"{(int)t.TotalDays} d {t.Hours} h" :
        t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes} min" :
        $"{Math.Max((int)t.TotalMinutes, 0)} min";

    public override ValueTask DisposeAsync()
    {
        if (_night is not null) _night.Changed -= OnNightChanged;
        _disarm.Dispose();
        return base.DisposeAsync();
    }
}
