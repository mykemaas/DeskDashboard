using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeskDashboard.Core.Diagnostics;
using DeskDashboard.Core.Widgets;

namespace DeskDashboard.Widgets.Clock;

/// <summary>
/// The on-panel info sheet, opened by a long-press on the clock (plan/10-web-admin.md § Touchscreen settings;
/// mockup DD.infoSheet): the admin URL as text and a QR code, a few status lines, and "Restart dashboard" with a
/// two-tap confirm. Night mode and Screen off are shown disabled until Phase 6.
/// </summary>
public sealed partial class InfoSheetViewModel : WidgetViewModel
{
    internal static readonly TimeSpan ConfirmWindow = TimeSpan.FromSeconds(3);
    private const string RestartIdle = "Restart dashboard";
    private const string RestartArmed = "Tap again to restart";

    private readonly IAppControl? _app;
    private readonly ITimer _disarm;

    public InfoSheetViewModel(SystemSnapshot s, IAppControl? app, TimeProvider time)
    {
        _app = app;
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
        _disarm.Dispose();
        return base.DisposeAsync();
    }
}
