namespace DeskDashboard.Contracts;

/// <summary>Routes shared by the Pi and the agents (plan/09-kvm-control-hardware.md § API, plan/05 § Command channel).</summary>
public static class KvmRoutes
{
    public const string Hub = "/hubs/agent";
    public const string Report = "/api/v1/kvm/report";
    public const string State = "/api/v1/kvm/state";
    public const string Toggle = "/api/v1/kvm/toggle";
    public const string SelectTemplate = "/api/v1/kvm/select/{machineId}";

    /// <summary>The Pi's agent package (Phase 8 self-update): version and hash, and this PC's zip. Agent token.</summary>
    public const string PackageInfo = "/api/v1/agent/package/info";
    public const string Package = "/api/v1/agent/package";

    /// <summary>The agent renames its own PC on the panel (Phase 8.3; the admin KVM page edits the same name). Agent token.</summary>
    public const string AgentName = "/api/v1/agent/name";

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

    /// <summary>One launcher or panel-button icon, sent once per hash.</summary>
    Task Icon(IconDto icon);

    /// <summary>The PC's active context profile (Phase 5), on connect and on every change; icons it uses come first.</summary>
    Task ActiveProfile(ActiveProfileDto active);

    /// <summary>A new Slack notification on the PC (Phase 5B). The Pi keeps the latest 50 per PC, in memory only.</summary>
    Task SlackNotification(SlackNotificationDto notification);

    /// <summary>The PC's unseen Slack counts, on connect and on every change.</summary>
    Task SlackSummary(SlackSummaryDto summary);

    /// <summary>The PC's Claude Code usage (Phase 5B), on connect and on change, at most every 10 s.</summary>
    Task ClaudeUsage(ClaudeUsageDto usage);

    /// <summary>The PC's meetings (Phase 9: Outlook on that PC), on connect and when they change.</summary>
    Task Calendar(CalendarDto calendar);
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

    /// <summary>
    /// A context-panel button was tapped (Phase 5). The PC re-checks that the profile is still active (and, for a
    /// Foreground profile, still in front) before it sends anything: <see cref="CommandOutcome.NotActive"/> or
    /// <see cref="CommandOutcome.NotForeground"/> otherwise.
    /// </summary>
    Task<CommandResult> InvokeButton(string profileId, string buttonId);

    /// <summary>Opens Slack on the PC: that notification's conversation if it's known, else just Slack (Phase 5B).</summary>
    Task<CommandResult> OpenSlack(string? notificationId);

    /// <summary>The panel's Slack feed was opened: the PC's unseen count goes to 0.</summary>
    Task SlackSeen();

    /// <summary>Join this meeting (Phase 9): the PC opens the Teams/Zoom link it found. Unknown ids are refused.</summary>
    Task<CommandResult> JoinMeeting(string eventId);
}

/// <summary>The agent package the Pi carries: its version ("0.2.0+1a2b3c4") and KvmAgent.exe's SHA-256 (hex), for self-update.</summary>
public sealed record AgentPackageInfo(string Version, string ExeSha256, DateTimeOffset? BuiltAt = null);

/// <summary>A PC's name on the panel (up to <see cref="MaxLength"/> characters), set from its agent.</summary>
public sealed record AgentNameDto(string DisplayName)
{
    public const int MaxLength = 16;
}
