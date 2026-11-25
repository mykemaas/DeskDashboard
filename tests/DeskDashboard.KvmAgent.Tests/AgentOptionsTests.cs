namespace DeskDashboard.KvmAgent.Tests;

public sealed class AgentOptionsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "dd-agent-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static readonly DeviceMatcher[] Phase08 =
    [
        new() { Role = "Hub", Vid = "05E3", Pid = "0610" },
        new() { Role = "Receiver", Vid = "046D", Pid = "C52B" },
        new() { Role = "Keyboard", Vid = "1A2C", Pid = "4324" },
    ];

    private static UsbDevice Dev(string vid, string pid, string name = "") => new($@"USB\VID_{vid}&PID_{pid}\1", vid, pid, name);

    [Fact]
    public void Any_matcher_present_means_present_with_roles_mapped()
    {
        var hubOnly = Presence.From([Dev("05E3", "0610")], Phase08);
        Assert.True(hubOnly.KeyboardPresent && hubOnly.MousePresent);

        var keyboardOnly = Presence.From([Dev("1a2c", "4324")], Phase08); // case-insensitive
        Assert.True(keyboardOnly.KeyboardPresent);
        Assert.False(keyboardOnly.MousePresent);

        var receiverOnly = Presence.From([Dev("046D", "C52B")], Phase08);
        Assert.False(receiverOnly.KeyboardPresent);
        Assert.True(receiverOnly.MousePresent);

        var none = Presence.From([Dev("045E", "028E", "Xbox controller")], Phase08);
        Assert.False(none.Any);
        Assert.Empty(none.Matched);
    }

    [Fact]
    public void Matched_lists_each_device_once()
    {
        var p = Presence.From([Dev("05E3", "0610"), Dev("05E3", "0610"), Dev("1A2C", "4324")], Phase08);
        Assert.Equal(["Hub 05E3:0610", "Keyboard 1A2C:4324"], p.Matched);
    }

    [Fact]
    public void Validate_explains_what_is_missing()
    {
        var problems = new AgentOptions { DashboardUrl = "deskdash.local" }.Validate();

        Assert.Contains(problems, p => p.Contains("MachineId"));
        Assert.Contains(problems, p => p.Contains("DashboardUrl"));
        Assert.Contains(problems, p => p.Contains("Token"));
        Assert.Contains(problems, p => p.Contains("discover"));
    }

    [Fact]
    public void A_downloaded_config_loads_and_validates()
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "appsettings.json");
        // The shape AgentConfigFile (Core) writes for the admin page's download.
        File.WriteAllText(path, """
            {
              "Agent": {
                "MachineId": "work", "DisplayName": "Work", "DashboardUrl": "http://192.168.1.132", "Token": "abc",
                "HeartbeatSeconds": 15, "PollSeconds": 5, "DebounceMilliseconds": 1000, "ToggleHotkey": "Ctrl+Alt+Win+K",
                "ShowTrayIcon": true,
                "Devices": [ { "Role": "Hub", "Vid": "05E3", "Pid": "0610" }, { "Role": "Keyboard", "Vid": "1A2C", "Pid": "4324" } ]
              }
            }
            """);

        var (options, found, _) = AgentOptions.Load(path);

        Assert.Equal(path, found);
        Assert.Equal("work", options!.MachineId);
        Assert.Equal(2, options.Devices.Count);
        Assert.Empty(options.Validate());
    }

    [Fact]
    public void Explicit_config_path_is_the_only_one_tried()
    {
        var (options, _, tried) = AgentOptions.Load(Path.Combine(_dir, "missing.json"));

        Assert.Null(options);
        Assert.Single(tried);
    }

    [Fact]
    public void Default_paths_start_with_local_app_data()
    {
        var paths = AgentOptions.CandidatePaths(null).ToList();

        Assert.Equal(3, paths.Count);
        Assert.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), paths[0]);
    }
}
