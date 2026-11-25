using System.Text.Json;
using System.Text.Json.Nodes;

namespace DeskDashboard.Core.Kvm;

/// <summary>
/// The agent's <c>appsettings.json</c>, downloaded per PC from the admin KVM page (plan/05-kvm-agent.md § Configuration).
/// The device matchers are the Phase 0.8 values, the same on both PCs because the devices hang off the KVM.
/// </summary>
public static class AgentConfigFile
{
    /// <summary>KVM hub (USB 2 side), Logitech Unifying receiver, keyboard. Present = any of them present.</summary>
    public static readonly (string Role, string Vid, string Pid)[] DefaultDevices =
    [
        ("Hub", "05E3", "0610"),
        ("Receiver", "046D", "C52B"),
        ("Keyboard", "1A2C", "4324"),
    ];

    public const string DefaultHotkey = "Ctrl+Alt+Win+K";

    /// <summary>The file's contents for <paramref name="machine"/>, pointing at <paramref name="dashboardUrl"/>.</summary>
    public static string Build(KvmMachine machine, string dashboardUrl)
    {
        var devices = new JsonArray();
        foreach (var (role, vid, pid) in DefaultDevices)
            devices.Add(new JsonObject { ["Role"] = role, ["Vid"] = vid, ["Pid"] = pid });

        var root = new JsonObject
        {
            ["Agent"] = new JsonObject
            {
                ["MachineId"] = machine.Id,
                ["DisplayName"] = string.IsNullOrWhiteSpace(machine.DisplayName) ? machine.Id : machine.DisplayName,
                ["DashboardUrl"] = dashboardUrl.TrimEnd('/'),
                ["Token"] = machine.Token,
                ["HeartbeatSeconds"] = 15,
                ["PollSeconds"] = 5,
                ["DebounceMilliseconds"] = 1000,
                ["ToggleHotkey"] = DefaultHotkey,
                ["ShowTrayIcon"] = true,
                ["Devices"] = devices,
            },
        };
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>"kvmagent-work.appsettings.json".</summary>
    public static string FileName(KvmMachine machine) => $"kvmagent-{machine.Id}.appsettings.json";
}
