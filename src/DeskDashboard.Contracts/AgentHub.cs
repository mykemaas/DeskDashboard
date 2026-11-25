namespace DeskDashboard.Contracts;

/// <summary>Routes shared by the Pi and the agents (plan/09-kvm-control-hardware.md § API, plan/05 § Command channel).</summary>
public static class KvmRoutes
{
    public const string Hub = "/hubs/agent";
    public const string Report = "/api/v1/kvm/report";
    public const string State = "/api/v1/kvm/state";
    public const string Toggle = "/api/v1/kvm/toggle";
    public const string SelectTemplate = "/api/v1/kvm/select/{machineId}";

    public static string Select(string machineId) => $"/api/v1/kvm/select/{Uri.EscapeDataString(machineId)}";
}

/// <summary>Agent → Pi calls over the SignalR hub. Method names are the wire names.</summary>
public interface IAgentHub
{
    /// <summary>The PC's current state (the HTTP fallback is <see cref="KvmRoutes.Report"/>).</summary>
    Task Report(KvmReport report);

    /// <summary>The hotkey: press the KVM button once, then wait for confirmation.</summary>
    Task<SwitchResult> Toggle();
}

/// <summary>Pi → agent calls over the SignalR hub. Later phases add commands (volume, launchers).</summary>
public interface IAgentClient
{
    /// <summary>The KVM picture changed (the agent's tray icon colour).</summary>
    Task State(KvmStateDto state);
}
