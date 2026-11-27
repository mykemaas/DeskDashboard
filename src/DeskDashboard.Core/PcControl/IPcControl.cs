using DeskDashboard.Contracts;

namespace DeskDashboard.Core.PcControl;

/// <summary>
/// Commands to a PC's agent (plan/04-widgets.md § PC Controls), and what the Pi knows about each PC's volume and
/// launchers. <paramref name="machineId"/> null means the PC that has the KVM right now. Commands to an offline PC fail
/// at once with <see cref="CommandOutcome.Offline"/>; nothing is queued.
/// </summary>
public interface IPcControl
{
    /// <summary>The PC commands go to when no machine is given: the selected PC (confirmed or inferred), else null.</summary>
    string? DefaultTarget { get; }

    PcControlSnapshot Get(string machineId);

    /// <summary>The cached PNG for a launcher icon, or null if it hasn't arrived.</summary>
    string? IconPath(string hash);

    Task<CommandResult> SetVolumeAsync(string? machineId, int volume, CancellationToken ct = default);
    Task<CommandResult> StepVolumeAsync(string? machineId, int delta, CancellationToken ct = default);
    Task<CommandResult> SetMuteAsync(string? machineId, bool muted, CancellationToken ct = default);
    Task<CommandResult> ToggleMuteAsync(string? machineId, CancellationToken ct = default);
    Task<CommandResult> LaunchAsync(string? machineId, string launcherId, CancellationToken ct = default);

    /// <summary>A context-panel button (Phase 5). The PC checks the profile is still active before acting.</summary>
    Task<CommandResult> InvokeButtonAsync(string? machineId, string profileId, string buttonId, CancellationToken ct = default);

    /// <summary>Opens Slack on that PC, at the notification's conversation when it's known (Phase 5B).</summary>
    Task<CommandResult> OpenSlackAsync(string machineId, string? notificationId, CancellationToken ct = default);

    /// <summary>Joins a meeting on the PC whose calendar it's from (Phase 9): the PC opens the link it found.</summary>
    Task<CommandResult> JoinMeetingAsync(string machineId, string eventId, CancellationToken ct = default);

    /// <summary>The panel's Slack feed was opened: every connected PC resets its unseen count.</summary>
    Task SlackSeenAsync();

    /// <summary>A PC's audio or launchers changed (machine id). Any thread.</summary>
    event EventHandler<string>? Changed;
}
