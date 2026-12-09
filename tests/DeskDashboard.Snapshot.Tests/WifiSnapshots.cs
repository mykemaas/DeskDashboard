using Avalonia.Headless.XUnit;
using DeskDashboard.Core.Diagnostics;
using DeskDashboard.Core.Network;
using DeskDashboard.Widgets.Clock;
using DeskDashboard.Widgets.Wifi;
using Microsoft.Extensions.Time.Testing;

namespace DeskDashboard.Snapshot.Tests;

/// <summary>The Wi-Fi sheet (Phase 10) on the full panel: the list of networks, and the password keyboard.</summary>
public sealed class WifiSnapshots
{
    [AvaloniaFact]
    public void Wifi_list() => Snapshot.MatchOverlay("wifi-list", new WifiSheetViewModel(new Wifi()));

    [AvaloniaFact]
    public void Wifi_password()
    {
        var vm = new WifiSheetViewModel(new Wifi());
        vm.ChooseCommand.Execute(vm.Networks.Single(n => n.Ssid == "Guest"));
        vm.Password = "hunter2";
        Snapshot.MatchOverlay("wifi-password", vm);
    }

    /// <summary>The info sheet with its four action rows (Wi-Fi added in Phase 10).</summary>
    [AvaloniaFact]
    public void Info_sheet()
    {
        var pi = new SystemSnapshot("deskdash", "192.168.1.132", "0.10.0", TimeSpan.FromMinutes(5), TimeSpan.FromHours(30.5), 52.4,
            new ThrottleState(0x0), -58, true);
        var vm = new InfoSheetViewModel(pi, null, new FakeTimeProvider(),
            wifi: new WifiStatus(WifiLinkState.Connected, "Example WiFi", 100, false), openWifi: () => { });
        Snapshot.MatchOverlay("info-sheet", vm);
    }

    private sealed class Wifi : IWifiControl
    {
        public bool IsSupported => true;

        public Task<WifiStatus> GetStatusAsync(CancellationToken ct = default) =>
            Task.FromResult(new WifiStatus(WifiLinkState.Disconnected, null, null, false));

        public Task<IReadOnlyList<WifiNetwork>> ScanAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<WifiNetwork>>(
        [
            new("Example WiFi", 100, "WPA1 WPA2", false, true),
            new("Guest", 72, "WPA2", false, false),
            new("Acme_0A1B2C3D", 55, "WPA2 WPA3", false, false),
            new("Sam'sPalace", 47, "WPA2", false, false),
            new("xyz", 45, "WPA2 WPA3", false, false),
            new("Cafe", 40, "", false, false),
            new("OpenWrt", 34, "WPA2", false, false),
        ]);

        public Task<WifiConnectResult> ConnectAsync(string ssid, string? password, CancellationToken ct = default) =>
            Task.FromResult(WifiConnectResult.Success);
    }
}
