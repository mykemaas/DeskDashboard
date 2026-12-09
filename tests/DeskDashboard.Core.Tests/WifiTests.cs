using DeskDashboard.Core.Network;
using Microsoft.Extensions.Time.Testing;

namespace DeskDashboard.Core.Tests;

public class NmcliParserTests
{
    [Fact]
    public void Terse_lines_split_on_unescaped_colons()
    {
        Assert.Equal(["*", "Café: 5G", "72", "WPA2"], NmcliParser.SplitTerse(@"*:Café\: 5G:72:WPA2"));
        Assert.Equal(["a\\b", ""], NmcliParser.SplitTerse(@"a\\b:"));
    }

    [Theory]
    [InlineData("connected", WifiLinkState.Connected)]
    [InlineData("connected (site only)", WifiLinkState.Connected)]
    [InlineData("connecting (getting IP configuration)", WifiLinkState.Connecting)]
    [InlineData("disconnected", WifiLinkState.Disconnected)]
    [InlineData("unavailable", WifiLinkState.Unavailable)]
    [InlineData("unmanaged", WifiLinkState.Unavailable)]
    public void Device_states_map(string state, WifiLinkState expected) => Assert.Equal(expected, NmcliParser.MapState(state));

    [Fact]
    public void Networks_merge_access_points_and_sort_connected_saved_then_signal()
    {
        // The scan from the Pi when it dropped off (2026-12-09), with the network names replaced: two access points broadcast "Example WiFi".
        const string output = """
             :Example WiFi:100:WPA1 WPA2
             :Example WiFi:79:WPA1 WPA2
             ::79:WPA2 WPA3
             :Acme_0A1B2C3D:55:WPA2 WPA3
             :Sam's\:Palace:47:WPA2
             :OpenCafe:60:
            """;
        var list = NmcliParser.ParseNetworks(output, new HashSet<string> { "Sam's:Palace" });

        Assert.Equal(["Sam's:Palace", "Example WiFi", "OpenCafe", "Acme_0A1B2C3D"], list.Select(n => n.Ssid));
        Assert.Equal(100, list[1].SignalPercent);
        Assert.True(list[0].Saved);
        Assert.False(list[2].IsSecured);
        Assert.True(list[1].IsSecured);
    }

    [Fact]
    public void The_network_in_use_comes_first_even_if_a_weaker_access_point_carries_the_mark()
    {
        const string output = " :Home:90:WPA2\n*:Home:40:WPA2\n :Other:95:WPA2\n";
        var list = NmcliParser.ParseNetworks(output, new HashSet<string>());
        Assert.Equal("Home", list[0].Ssid);
        Assert.True(list[0].InUse);
        Assert.Equal(90, list[0].SignalPercent);
    }

    [Theory]
    [InlineData("Error: Connection activation failed: Secrets were required, but not provided.", "Wrong password")]
    [InlineData("Error: 802-11-wireless-security.psk: property is invalid.", "isn't valid")]
    [InlineData("Error: No network with SSID 'Gone' found.", "out of range")]
    [InlineData("Error: Failed to add/activate new connection: Not authorized to control networking.", "setup.sh")]
    [InlineData("Error: Timeout expired (25 seconds)", "in time")]
    [InlineData("Error: Something new.", "Something new.")]
    [InlineData("", "Couldn't connect.")]
    public void Errors_become_one_line_for_the_panel(string stderr, string expected) =>
        Assert.Contains(expected, NmcliParser.Friendly(stderr));
}

public class NmcliWifiControlTests
{
    private const string Uuid = "0b6c-uuid";

    private sealed class FakeRunner : ICommandRunner
    {
        public readonly List<string> Calls = [];
        public readonly Dictionary<string, CommandResult> Answers = new();

        public Task<CommandResult> RunAsync(string file, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct)
        {
            var line = string.Join(' ', args);
            Calls.Add(line);
            var match = Answers.Where(a => line.StartsWith(a.Key, StringComparison.Ordinal)).OrderByDescending(a => a.Key.Length).FirstOrDefault();
            return Task.FromResult(match.Value ?? new CommandResult(0, "", ""));
        }

        public void Ok(string prefix, string stdout = "") => Answers[prefix] = new CommandResult(0, stdout, "");
        public void Fail(string prefix, string stderr) => Answers[prefix] = new CommandResult(10, "", stderr);
    }

    private static FakeRunner WithSavedProfile(string ssid)
    {
        var run = new FakeRunner();
        run.Ok("-t -f UUID,TYPE connection show", $"{Uuid}:802-11-wireless\nffff-lo:loopback\n");
        run.Ok($"-t -g 802-11-wireless.ssid connection show {Uuid}", ssid + "\n");
        return run;
    }

    [Fact]
    public async Task Status_reads_the_device_and_the_network_in_use()
    {
        var run = new FakeRunner();
        run.Ok("-t -f DEVICE,TYPE,STATE device status", "wlan0:wifi:connected\neth0:ethernet:unavailable\nlo:loopback:connected (externally)\n");
        run.Ok("-t -f IN-USE,SSID,SIGNAL,SECURITY device wifi list --rescan no", "*:Example WiFi:100:WPA2\n :Other:40:WPA2\n");
        var status = await new NmcliWifiControl(run).GetStatusAsync();
        Assert.Equal(new WifiStatus(WifiLinkState.Connected, "Example WiFi", 100, false), status);
    }

    [Fact]
    public async Task Status_without_a_wifi_device_is_unavailable_and_notes_ethernet()
    {
        var run = new FakeRunner();
        run.Ok("-t -f DEVICE,TYPE,STATE device status", "eth0:ethernet:connected\n");
        var status = await new NmcliWifiControl(run).GetStatusAsync();
        Assert.Equal(WifiLinkState.Unavailable, status.State);
        Assert.True(status.WiredConnected);
    }

    [Fact]
    public async Task A_saved_network_is_brought_up_by_its_uuid_not_its_name()
    {
        // The profile Imager wrote is called "netplan-wlan0-Example WiFi"; "connection up 'Example WiFi'" fails.
        var run = WithSavedProfile("Example WiFi");
        var result = await new NmcliWifiControl(run).ConnectAsync("Example WiFi", null);
        Assert.True(result.Ok);
        Assert.Contains($"-w {NmcliWifiControl.ConnectWaitSeconds} connection up {Uuid}", run.Calls);
        Assert.DoesNotContain(run.Calls, c => c.Contains("device wifi connect"));
    }

    [Fact]
    public async Task A_new_password_for_a_saved_network_updates_the_profile_first()
    {
        var run = WithSavedProfile("Example WiFi");
        await new NmcliWifiControl(run).ConnectAsync("Example WiFi", "letmein99!");
        var modify = run.Calls.FindIndex(c => c == $"connection modify {Uuid} wifi-sec.psk letmein99!");
        var up = run.Calls.FindIndex(c => c.EndsWith($"connection up {Uuid}", StringComparison.Ordinal));
        Assert.InRange(modify, 0, up - 1);
    }

    [Fact]
    public async Task A_new_network_is_joined_with_device_wifi_connect()
    {
        var run = new FakeRunner();
        var result = await new NmcliWifiControl(run).ConnectAsync("Guest", "longenough");
        Assert.True(result.Ok);
        Assert.Contains($"-w {NmcliWifiControl.ConnectWaitSeconds} device wifi connect Guest password longenough", run.Calls);
    }

    [Fact]
    public async Task A_saved_network_whose_password_is_refused_asks_for_one()
    {
        var run = WithSavedProfile("Example WiFi");
        run.Fail("-w", "Error: Connection activation failed: Secrets were required, but not provided.");
        var result = await new NmcliWifiControl(run).ConnectAsync("Example WiFi", null);
        Assert.False(result.Ok);
        Assert.True(result.NeedsPassword);
    }

    [Fact]
    public async Task A_wrong_typed_password_is_an_error_not_another_prompt()
    {
        var run = new FakeRunner();
        run.Fail("-w", "Error: Connection activation failed: Secrets were required, but not provided.");
        var result = await new NmcliWifiControl(run).ConnectAsync("Guest", "wrongpass");
        Assert.False(result.NeedsPassword);
        Assert.Contains("Wrong password", result.Error);
    }

    [Fact]
    public async Task Scanning_turns_the_radio_on_and_falls_back_to_the_last_results()
    {
        var run = new FakeRunner();
        run.Ok("radio wifi", "disabled\n");
        run.Ok("radio wifi on");
        run.Fail("-t -f IN-USE,SSID,SIGNAL,SECURITY device wifi list --rescan yes", "Error: Scanning not allowed while unavailable.");
        run.Ok("-t -f IN-USE,SSID,SIGNAL,SECURITY device wifi list --rescan no", " :Home:80:WPA2\n");
        var list = await new NmcliWifiControl(run).ScanAsync();
        Assert.Contains("radio wifi on", run.Calls);
        Assert.Equal("Home", Assert.Single(list).Ssid);
    }
}

public class WifiMonitorTests
{
    private sealed class FakeWifi : IWifiControl
    {
        public WifiStatus Status = new(WifiLinkState.Connected, "Home", 80, false);
        public bool IsSupported => true;
        public Task<WifiStatus> GetStatusAsync(CancellationToken ct = default) => Task.FromResult(Status);
        public Task<IReadOnlyList<WifiNetwork>> ScanAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<WifiNetwork>>([]);
        public Task<WifiConnectResult> ConnectAsync(string ssid, string? password, CancellationToken ct = default) => Task.FromResult(WifiConnectResult.Success);
    }

    [Fact]
    public async Task Wifi_counts_as_lost_only_after_it_has_been_down_a_while()
    {
        var wifi = new FakeWifi();
        var time = new FakeTimeProvider();
        var monitor = new WifiMonitor(wifi, time);
        var changes = 0;
        monitor.Changed += (_, _) => changes++;

        await monitor.CheckAsync();
        Assert.False(monitor.IsLost);

        wifi.Status = new WifiStatus(WifiLinkState.Disconnected, null, null, false);
        await monitor.CheckAsync();
        Assert.False(monitor.IsLost); // a blip

        time.Advance(WifiMonitor.LostAfter);
        await monitor.CheckAsync();
        Assert.True(monitor.IsLost);

        wifi.Status = new WifiStatus(WifiLinkState.Connected, "Home", 80, false);
        await monitor.CheckAsync();
        Assert.False(monitor.IsLost);
        Assert.Equal(4, changes);
    }

    [Fact]
    public async Task Ethernet_up_means_wifi_isnt_missed()
    {
        var wifi = new FakeWifi { Status = new WifiStatus(WifiLinkState.Disconnected, null, null, WiredConnected: true) };
        var time = new FakeTimeProvider();
        var monitor = new WifiMonitor(wifi, time);
        await monitor.CheckAsync();
        time.Advance(TimeSpan.FromMinutes(5));
        await monitor.CheckAsync();
        Assert.False(monitor.IsLost);
    }

    [Fact]
    public async Task An_unknown_reading_keeps_the_last_state()
    {
        var wifi = new FakeWifi { Status = new WifiStatus(WifiLinkState.Disconnected, null, null, false) };
        var time = new FakeTimeProvider();
        var monitor = new WifiMonitor(wifi, time);
        await monitor.CheckAsync();
        time.Advance(WifiMonitor.LostAfter);
        await monitor.CheckAsync();
        wifi.Status = WifiStatus.Unknown;
        await monitor.CheckAsync();
        Assert.True(monitor.IsLost);
    }
}
