using System.IO.Compression;
using System.Text.Json.Nodes;
using DeskDashboard.KvmAgent.Settings;

namespace DeskDashboard.KvmAgent.Tests;

public sealed class SettingsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("kvmagent-settings-").FullName;
    private string Config => Path.Combine(_dir, "appsettings.json");

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private void WriteConfig(string extra = "") => File.WriteAllText(Config, $$"""
        {
          "Logging": { "LogLevel": { "Default": "Information" } },
          "Agent": {
            "MachineId": "home",
            "DisplayName": "Home",
            "DashboardUrl": "http://192.168.1.132",
            "Token": "secret-token-3fQk",
            "ToggleHotkey": "Ctrl+Alt+Win+K",
            "Devices": [ { "Role": "Hub", "Vid": "05E3", "Pid": "0610" } ]{{extra}}
          }
        }
        """);

    [Fact]
    public void A_change_is_saved_with_a_backup_and_the_rest_of_the_file_kept()
    {
        WriteConfig(""", "Future": 42""");
        var before = File.ReadAllText(Config);

        var (saved, problems) = AgentSettingsFile.Update(Config, o => { o.ToggleHotkey = "Ctrl+Shift+F12"; o.DisplayName = "Desk"; });

        Assert.Empty(problems);
        Assert.Equal("Desk", saved!.DisplayName);
        Assert.Equal(before, File.ReadAllText(Config + ".bak"));
        var text = File.ReadAllText(Config);
        Assert.Contains("\"Ctrl+Shift+F12\"", text); // readable, not +
        var json = JsonNode.Parse(text)!;
        Assert.Equal("Information", (string?)json["Logging"]!["LogLevel"]!["Default"]);
        Assert.Equal(42, (int?)json["Agent"]!["Future"]);
        Assert.Equal("secret-token-3fQk", (string?)json["Agent"]!["Token"]);
        var (reloaded, _, _) = AgentOptions.Load(Config);
        Assert.Equal("Ctrl+Shift+F12", reloaded!.ToggleHotkey);
        Assert.Single(reloaded.Devices);
    }

    [Fact]
    public void An_invalid_change_writes_nothing()
    {
        WriteConfig();
        var before = File.ReadAllText(Config);

        var (saved, problems) = AgentSettingsFile.Update(Config, o => { o.DashboardUrl = "192.168.1.132"; o.HeartbeatSeconds = 1; });

        Assert.Null(saved);
        Assert.Equal(2, problems.Count);
        Assert.Equal(before, File.ReadAllText(Config));
        Assert.False(File.Exists(Config + ".bak"));
    }

    [Fact]
    public void Devices_are_written_as_a_list()
    {
        WriteConfig();
        AgentSettingsFile.Update(Config, o => o.Devices = [new() { Role = "Hub", Vid = "05E3", Pid = "0626" }, new() { Role = "Receiver", Vid = "046D", Pid = "C52B" }]);
        var (reloaded, _, _) = AgentOptions.Load(Config);
        Assert.Equal(["Hub 05E3:0626", "Receiver 046D:C52B"], reloaded!.Devices.Select(d => $"{d.Role} {d.Vid}:{d.Pid}"));
    }

    [Fact]
    public void Copying_to_the_live_options_gives_a_new_device_list()
    {
        var live = new AgentOptions { MachineId = "home", Devices = [new() { Role = "Hub", Vid = "1", Pid = "2" }] };
        var old = live.Devices;
        AgentSettingsFile.CopyTo(new AgentOptions { MachineId = "home", ToggleHotkey = "Ctrl+Alt+J", Devices = [new() { Role = "Mouse", Vid = "3", Pid = "4" }] }, live);
        Assert.NotSame(old, live.Devices);
        Assert.Equal("Ctrl+Alt+J", live.ToggleHotkey);
        Assert.Equal("Mouse", live.Devices[0].Role);
    }

    [Fact]
    public void Tokens_are_masked()
    {
        Assert.Equal("••••••••3fQk", AgentSettingsFile.Mask("secret-token-3fQk"));
        Assert.Equal("•••", AgentSettingsFile.Mask("abc"));
    }

    [Theory]
    [InlineData(true, true, false, true, "K", "Ctrl+Alt+Win+K")]
    [InlineData(true, false, true, false, "D5", "Ctrl+Shift+5")]
    [InlineData(false, true, false, false, "F12", "Alt+F12")]
    [InlineData(true, true, false, false, "LControlKey", null)]
    [InlineData(false, false, false, true, "LWin", null)]
    public void Recorded_chords_read_like_the_config(bool ctrl, bool alt, bool shift, bool win, string key, string? expected) =>
        Assert.Equal(expected, HotkeyText.From(ctrl, alt, shift, win, key));

    [Fact]
    public void Chords_that_cant_be_hotkeys_say_why()
    {
        Assert.Null(HotkeyText.Problem("Ctrl+Alt+Win+K"));
        Assert.Null(HotkeyText.Problem("Ctrl+Shift+5"));
        Assert.Contains("single key", HotkeyText.Problem("K"));
        Assert.Contains("Shift alone", HotkeyText.Problem("Shift+K"));
        Assert.Equal(HotkeyText.Default, HotkeyText.From(true, true, false, true, "K"));
        Assert.NotNull(Hotkey.Parse(HotkeyText.From(true, false, false, false, "Oemplus")));
    }

    private static Dictionary<string, UsbDevice> Usb(params string[] ids) =>
        ids.ToDictionary(id => id, id => new UsbDevice(id, id[..4], id[5..9], id.StartsWith("05E3") ? "Generic USB Hub" : id.StartsWith("046D") ? "USB Receiver" : "Webcam"));

    [Fact]
    public void Discovery_finds_what_left_and_came_back()
    {
        const string hub = "05E3:0610#1", hub2 = "05E3:0610#2", receiver = "046D:C52B#1", cam = "0BDA:5830#1";
        var t = new DateTimeOffset(2026, 11, 26, 9, 0, 0, TimeSpan.Zero);
        var d = new DeviceDiscovery(Usb(hub, hub2, receiver, cam), TimeSpan.FromSeconds(4));

        Assert.Equal(DiscoveryStage.SwitchAway, d.Feed(Usb(hub, hub2, receiver, cam), t));
        Assert.Equal(DiscoveryStage.SettlingAway, d.Feed(Usb(hub2, receiver, cam), t.AddSeconds(1)));  // devices leave one by one
        Assert.Equal(DiscoveryStage.SettlingAway, d.Feed(Usb(cam), t.AddSeconds(2)));
        Assert.Equal(DiscoveryStage.SettlingAway, d.Feed(Usb(cam), t.AddSeconds(5)));
        Assert.Equal(DiscoveryStage.SwitchBack, d.Feed(Usb(cam), t.AddSeconds(6)));
        Assert.Equal(DiscoveryStage.SettlingBack, d.Feed(Usb(cam, hub, hub2), t.AddSeconds(20)));
        Assert.Equal(DiscoveryStage.SettlingBack, d.Feed(Usb(cam, hub, hub2, receiver), t.AddSeconds(21)));
        Assert.Equal(DiscoveryStage.Done, d.Feed(Usb(cam, hub, hub2, receiver), t.AddSeconds(25)));

        Assert.Equal(["046D:C52B Receiver", "05E3:0610 Hub"], d.Moved.Select(m => $"{m.Device.VidPid} {m.Role}"));
    }

    [Fact]
    public void Discovery_ignores_a_blip_that_settles_back_to_the_start()
    {
        var t = DateTimeOffset.UnixEpoch;
        var d = new DeviceDiscovery(Usb("05E3:0610#1", "0BDA:5830#1"), TimeSpan.FromSeconds(4));
        d.Feed(Usb("0BDA:5830#1"), t);
        d.Feed(Usb("05E3:0610#1", "0BDA:5830#1"), t.AddSeconds(1));
        Assert.Equal(DiscoveryStage.SwitchAway, d.Feed(Usb("05E3:0610#1", "0BDA:5830#1"), t.AddSeconds(6)));
    }

    [Fact]
    public void Discovery_says_when_nothing_came_back()
    {
        var t = DateTimeOffset.UnixEpoch;
        var d = new DeviceDiscovery(Usb("05E3:0610#1", "0BDA:5830#1"), TimeSpan.FromSeconds(1));
        d.Feed(Usb("0BDA:5830#1"), t);
        d.Feed(Usb("0BDA:5830#1"), t.AddSeconds(2));
        d.Feed(Usb("0BDA:5830#1", "1234:5678#1"), t.AddSeconds(3)); // something else arrived instead
        Assert.Equal(DiscoveryStage.NothingMoved, d.Feed(Usb("0BDA:5830#1", "1234:5678#1"), t.AddSeconds(5)));
    }

    private const string PackageJson = """{ "Agent": { "MachineId": "work", "DisplayName": "Work", "DashboardUrl": "http://192.168.1.132", "Token": "t0k" } }""";

    [Fact]
    public void A_package_is_read_from_its_zip_or_json()
    {
        var zip = Path.Combine(_dir, "DeskDashboard-KvmAgent-work.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        using (var w = new StreamWriter(archive.CreateEntry("work-appsettings.json").Open())) w.Write(PackageJson);
        var json = Path.Combine(_dir, "appsettings.json");
        File.WriteAllText(json, PackageJson);

        var expected = new PackageSettings("work", "Work", "http://192.168.1.132", "t0k");
        Assert.Equal(expected, PackageSettings.Read(zip));
        Assert.Equal(expected, PackageSettings.Read(json));
    }

    [Fact]
    public void Something_else_isnt_a_package()
    {
        var notJson = Path.Combine(_dir, "notes.json");
        File.WriteAllText(notJson, "hello");
        Assert.Throws<InvalidDataException>(() => PackageSettings.Read(notJson));
        var noToken = Path.Combine(_dir, "partial.json");
        File.WriteAllText(noToken, """{ "Agent": { "MachineId": "work" } }""");
        Assert.Throws<InvalidDataException>(() => PackageSettings.Read(noToken));
        var emptyZip = Path.Combine(_dir, "empty.zip");
        ZipFile.Open(emptyZip, ZipArchiveMode.Create).Dispose();
        Assert.Throws<InvalidDataException>(() => PackageSettings.Read(emptyZip));
    }
}
