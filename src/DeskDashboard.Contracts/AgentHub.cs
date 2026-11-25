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

    /// <summary>The PC's volume and mute (Phase 4), on connect and on every change.</summary>
    Task Audio(AudioStateDto audio);

    /// <summary>The PC's launchers in panel order (Phase 4), on connect and when launchers.json changes.</summary>
    Task Launchers(LauncherListDto launchers);

    /// <summary>One launcher icon, sent once per hash.</summary>
    Task Icon(IconDto icon);
}

/// <summary>Pi → agent calls over the SignalR hub: state pushes, and commands the PC answers (client results).</summary>
public interface IAgentClient
{
    /// <summary>The KVM picture changed (the agent's tray icon colour).</summary>
    Task State(KvmStateDto state);

    // Commands (Phase 4). SignalR client results: the PC answers each one, so the panel can show ✓ or ⚠.

    /// <summary>Sets the default output device's volume, 0–100.</summary>
    Task<CommandResult> SetVolume(int volume);

    /// <summary>Changes the volume by <paramref name="delta"/> points (the panel's −/+ use 5).</summary>
    Task<CommandResult> StepVolume(int delta);

    Task<CommandResult> SetMute(bool muted);

    Task<CommandResult> ToggleMute();

    /// <summary>Runs the launcher with this id from the PC's own list. Unknown ids are refused.</summary>
    Task<CommandResult> Launch(string launcherId);
}
