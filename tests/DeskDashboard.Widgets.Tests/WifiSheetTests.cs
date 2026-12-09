using Avalonia;
using Avalonia.Headless.XUnit;
using DeskDashboard.Core.Diagnostics;
using DeskDashboard.Core.Network;
using DeskDashboard.Core.Time;
using DeskDashboard.Core.UI;
using DeskDashboard.Widgets.Clock;
using DeskDashboard.Widgets.Wifi;
using Microsoft.Extensions.Time.Testing;

namespace DeskDashboard.Widgets.Tests;

internal sealed class FakeWifi : IWifiControl
{
    public WifiStatus Status = new(WifiLinkState.Disconnected, null, null, false);
    public List<WifiNetwork> Networks =
    [
        new("Example WiFi", 100, "WPA1 WPA2", InUse: false, Saved: true),
        new("Guest", 70, "WPA2", InUse: false, Saved: false),
        new("Cafe", 40, "", InUse: false, Saved: false),
    ];
    public readonly List<(string Ssid, string? Password)> Connects = [];
    public Func<string, string?, WifiConnectResult> Answer = (_, _) => WifiConnectResult.Success;
    public int Scans;

    public bool IsSupported => true;

    public Task<WifiStatus> GetStatusAsync(CancellationToken ct = default) => Task.FromResult(Status);

    public Task<IReadOnlyList<WifiNetwork>> ScanAsync(CancellationToken ct = default)
    {
        Scans++;
        return Task.FromResult<IReadOnlyList<WifiNetwork>>(Networks);
    }

    public Task<WifiConnectResult> ConnectAsync(string ssid, string? password, CancellationToken ct = default)
    {
        Connects.Add((ssid, password));
        var result = Answer(ssid, password);
        if (result.Ok) Status = new WifiStatus(WifiLinkState.Connected, ssid, 90, false);
        return Task.FromResult(result);
    }
}

public class WifiSheetTests
{
    private static WifiNetworkItem Item(WifiSheetViewModel vm, string ssid) => vm.Networks.Single(n => n.Ssid == ssid);

    [AvaloniaFact]
    public void Opens_on_the_list_of_networks()
    {
        var wifi = new FakeWifi();
        var vm = new WifiSheetViewModel(wifi);
        Assert.True(vm.IsList);
        Assert.Equal("Not connected", vm.Header);
        Assert.Equal(["Example WiFi", "Guest", "Cafe"], vm.Networks.Select(n => n.Ssid));
        Assert.Equal("Saved", Item(vm, "Example WiFi").Detail);
        Assert.False(vm.IsScanning);
    }

    [AvaloniaFact]
    public void A_saved_network_is_joined_without_asking_and_the_sheet_closes_itself()
    {
        var wifi = new FakeWifi();
        var overlay = new OverlayService();
        var time = new FakeTimeProvider();
        var vm = new WifiSheetViewModel(wifi, overlay, null, time);
        overlay.Show(vm);

        vm.ChooseCommand.Execute(Item(vm, "Example WiFi"));

        Assert.Equal(("Example WiFi", (string?)null), Assert.Single(wifi.Connects));
        Assert.True(vm.IsList);
        Assert.Equal("Connected to Example WiFi", vm.Header);
        Assert.False(vm.MessageIsError);
        Assert.True(Item(vm, "Example WiFi").InUse);

        time.Advance(WifiSheetViewModel.CloseAfterSuccess);
        Assert.Null(overlay.Current);
    }

    [AvaloniaFact]
    public void A_new_secured_network_asks_for_a_password_of_at_least_8_characters()
    {
        var wifi = new FakeWifi();
        var vm = new WifiSheetViewModel(wifi);

        vm.ChooseCommand.Execute(Item(vm, "Guest"));
        Assert.True(vm.IsPassword);
        Assert.Equal("Guest", vm.TargetSsid);
        Assert.Empty(wifi.Connects);

        vm.Password = "short";
        Assert.False(vm.ConnectCommand.CanExecute(null));
        Assert.Equal("•••••", vm.DisplayPassword);
        vm.ToggleShowPasswordCommand.Execute(null);
        Assert.Equal("short", vm.DisplayPassword);

        vm.Password = "longenough";
        Assert.True(vm.ConnectCommand.CanExecute(null));
        vm.ConnectCommand.Execute(null);
        Assert.Equal(("Guest", "longenough"), Assert.Single(wifi.Connects));
        Assert.True(vm.IsList);
        Assert.Equal("", vm.Password); // not kept around
    }

    [AvaloniaFact]
    public void An_open_network_is_joined_straight_away()
    {
        var wifi = new FakeWifi();
        var vm = new WifiSheetViewModel(wifi);
        vm.ChooseCommand.Execute(Item(vm, "Cafe"));
        Assert.Equal(("Cafe", (string?)null), Assert.Single(wifi.Connects));
    }

    [AvaloniaFact]
    public void A_saved_password_that_no_longer_works_asks_for_the_new_one()
    {
        var wifi = new FakeWifi { Answer = (_, pw) => pw is null ? new WifiConnectResult(false, NeedsPassword: true) : WifiConnectResult.Success };
        var vm = new WifiSheetViewModel(wifi);

        vm.ChooseCommand.Execute(Item(vm, "Example WiFi"));
        Assert.True(vm.IsPassword);
        Assert.True(vm.MessageIsError);
        Assert.Contains("saved password", vm.Message);

        vm.Password = "newpassword";
        vm.ConnectCommand.Execute(null);
        Assert.Equal(("Example WiFi", "newpassword"), wifi.Connects[^1]);
        Assert.Equal("Connected to Example WiFi", vm.Header);
    }

    [AvaloniaFact]
    public void A_wrong_password_keeps_the_keyboard_up_with_the_error()
    {
        var wifi = new FakeWifi { Answer = (_, _) => new WifiConnectResult(false, "Wrong password, or the network refused it.") };
        var vm = new WifiSheetViewModel(wifi);
        vm.ChooseCommand.Execute(Item(vm, "Guest"));
        vm.Password = "wrongpass1";
        vm.ConnectCommand.Execute(null);

        Assert.True(vm.IsPassword);
        Assert.Equal("Wrong password, or the network refused it.", vm.Message);
        Assert.Equal("", vm.Password);

        vm.BackCommand.Execute(null);
        Assert.True(vm.IsList);
        Assert.False(vm.HasMessage);
    }

    [AvaloniaFact]
    public void A_scan_error_shows_under_the_header()
    {
        var wifi = new ThrowingWifi();
        var vm = new WifiSheetViewModel(wifi);
        Assert.True(vm.HasMessage);
        Assert.True(vm.MessageIsError);
        Assert.Equal("The dashboard isn't allowed to change Wi-Fi.", vm.Message);
        Assert.True(vm.HasNoNetworks);
    }

    private sealed class ThrowingWifi : IWifiControl
    {
        public bool IsSupported => true;
        public Task<WifiStatus> GetStatusAsync(CancellationToken ct = default) => Task.FromResult(WifiStatus.Unknown);
        public Task<IReadOnlyList<WifiNetwork>> ScanAsync(CancellationToken ct = default) =>
            throw new WifiException("The dashboard isn't allowed to change Wi-Fi.");
        public Task<WifiConnectResult> ConnectAsync(string ssid, string? password, CancellationToken ct = default) =>
            Task.FromResult(WifiConnectResult.Success);
    }
}

public class TouchKeyboardTests
{
    [AvaloniaFact]
    public void Types_letters_shifted_letters_symbols_and_backspace()
    {
        var kb = new TouchKeyboard();
        kb.Press("a");
        kb.Press("⇧");
        Assert.Equal(TouchKeyboard.ShiftState.Once, kb.Shift);
        kb.Press("b");
        Assert.Equal(TouchKeyboard.ShiftState.Off, kb.Shift); // one letter only
        kb.Press("c");
        kb.Press("?123");
        kb.Press("1");
        kb.Press("@");
        kb.Press("=\\<");
        kb.Press("{");
        kb.Press("\\");
        kb.Press("space");
        kb.Press("ABC");
        kb.Press("⌫");
        Assert.Equal("aBc1@{\\", kb.Text);
        Assert.Equal(TouchKeyboard.Layer.Letters, kb.CurrentLayer);
    }

    [AvaloniaFact]
    public void Shift_twice_is_caps_lock()
    {
        var kb = new TouchKeyboard();
        kb.Press("⇧");
        kb.Press("⇧");
        kb.Press("a");
        kb.Press("b");
        kb.Press("⇧");
        kb.Press("c");
        Assert.Equal("ABc", kb.Text);
    }

    [AvaloniaFact]
    public void Stops_at_max_length_and_enter_runs_the_command()
    {
        var ran = 0;
        var kb = new TouchKeyboard { MaxLength = 3, EnterCommand = new CommunityToolkit.Mvvm.Input.RelayCommand(() => ran++) };
        foreach (var c in "abcd") kb.Press(c.ToString());
        kb.Press("enter");
        Assert.Equal("abc", kb.Text);
        Assert.Equal(1, ran);
    }

    [Fact]
    public void Every_printable_ascii_character_can_be_typed()
    {
        // Wi-Fi passphrases are printable ASCII (32–126); each must be on some layer.
        var layers = typeof(TouchKeyboard).GetMethod("Rows", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var typed = new HashSet<char>(" ");
        foreach (var layer in Enum.GetValues<TouchKeyboard.Layer>())
        {
            var rows = (Array)layers.Invoke(null, [layer])!;
            foreach (Array row in rows)
            foreach (var key in row)
            {
                var text = (string?)key.GetType().GetProperty("Text")!.GetValue(key);
                if (text is null) continue;
                foreach (var c in text) { typed.Add(c); typed.Add(char.ToUpperInvariant(c)); }
            }
        }
        var missing = Enumerable.Range(32, 95).Select(i => (char)i).Where(c => !typed.Contains(c)).ToArray();
        Assert.Empty(missing);
    }
}

public class ClockWifiTests
{
    private sealed class Synced : ITimeSyncStatus
    {
        public bool IsSynchronized => true;
        public event EventHandler? Changed { add { } remove { } }
    }

    private sealed class Status : ISystemStatus
    {
        public SystemSnapshot Read() => new("deskdash", null, "1.0", TimeSpan.Zero, null, null, null, null, true);
    }

    [AvaloniaFact]
    public async Task While_wifi_is_lost_a_tap_on_the_clock_opens_the_wifi_sheet()
    {
        var wifi = new FakeWifi();
        var time = new FakeTimeProvider();
        var monitor = new WifiMonitor(wifi, time);
        var overlay = new OverlayService();
        var vm = new ClockWidgetViewModel(new ClockWidgetOptions(), new Synced(), time, overlay, wifiMonitor: monitor, wifi: wifi);

        await monitor.CheckAsync();
        time.Advance(WifiMonitor.LostAfter);
        await monitor.CheckAsync();
        Assert.True(vm.IsWifiLost);

        vm.OnTap(new Point(10, 10));
        Assert.IsType<WifiSheetViewModel>(overlay.Current);
        Assert.False(vm.ShowSeconds);
    }

    [AvaloniaFact]
    public void The_info_sheet_has_a_wifi_row_that_opens_the_wifi_sheet()
    {
        var wifi = new FakeWifi { Status = new WifiStatus(WifiLinkState.Connected, "Example WiFi", 90, false) };
        var time = new FakeTimeProvider();
        var monitor = new WifiMonitor(wifi, time);
        monitor.CheckAsync().GetAwaiter().GetResult();
        var overlay = new OverlayService();
        var vm = new ClockWidgetViewModel(new ClockWidgetOptions(), new Synced(), time, overlay, new Status(), wifiMonitor: monitor, wifi: wifi);

        vm.OnLongPress(default);
        var sheet = Assert.IsType<InfoSheetViewModel>(overlay.Current);
        Assert.True(sheet.CanWifi);
        Assert.Equal("Example WiFi", sheet.WifiName);

        sheet.OpenWifiCommand.Execute(null);
        Assert.IsType<WifiSheetViewModel>(overlay.Current);
    }
}
