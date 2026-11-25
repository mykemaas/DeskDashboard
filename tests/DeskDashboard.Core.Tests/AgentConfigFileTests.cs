using System.Text.Json;
using DeskDashboard.Core.Kvm;

namespace DeskDashboard.Core.Tests;

public sealed class AgentConfigFileTests
{
    [Fact]
    public void Config_has_the_machine_url_token_and_phase_0_8_devices()
    {
        var json = AgentConfigFile.Build(new KvmMachine { Id = "work", DisplayName = "Work", Port = 2, Token = "secret" }, "http://192.168.1.132/");
        var agent = JsonDocument.Parse(json).RootElement.GetProperty("Agent");

        Assert.Equal("work", agent.GetProperty("MachineId").GetString());
        Assert.Equal("Work", agent.GetProperty("DisplayName").GetString());
        Assert.Equal("http://192.168.1.132", agent.GetProperty("DashboardUrl").GetString());
        Assert.Equal("secret", agent.GetProperty("Token").GetString());
        Assert.Equal("Ctrl+Alt+Win+K", agent.GetProperty("ToggleHotkey").GetString());
        Assert.Equal(15, agent.GetProperty("HeartbeatSeconds").GetInt32());
        Assert.Equal(["05E3:0610", "046D:C52B", "1A2C:4324"],
            agent.GetProperty("Devices").EnumerateArray().Select(d => $"{d.GetProperty("Vid").GetString()}:{d.GetProperty("Pid").GetString()}"));
    }

    [Fact]
    public void Missing_name_falls_back_to_the_id() =>
        Assert.Contains("\"DisplayName\": \"home\"", AgentConfigFile.Build(new KvmMachine { Id = "home", Token = "t" }, "http://x"));

    [Fact]
    public void File_name_includes_the_machine() =>
        Assert.Equal("kvmagent-work.appsettings.json", AgentConfigFile.FileName(new KvmMachine { Id = "work" }));
}
