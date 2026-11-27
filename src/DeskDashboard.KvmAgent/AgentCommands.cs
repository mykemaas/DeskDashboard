using DeskDashboard.Contracts;
using DeskDashboard.KvmAgent.Audio;

namespace DeskDashboard.KvmAgent;

/// <summary>What the agent does for the Pi's commands (Phase 4). Each returns the PC's own answer.</summary>
public interface IAgentCommands
{
    Task<CommandResult> SetVolumeAsync(int volume);
    Task<CommandResult> StepVolumeAsync(int delta);
    Task<CommandResult> SetMuteAsync(bool muted);
    Task<CommandResult> ToggleMuteAsync();
    Task<CommandResult> LaunchAsync(string launcherId);
    Task<CommandResult> InvokeButtonAsync(string profileId, string buttonId);
    Task<CommandResult> OpenSlackAsync(string? notificationId);
    Task SlackSeenAsync();
    Task<CommandResult> JoinMeetingAsync(string eventId);
}

/// <summary>The agent's command handlers: volume through <see cref="AudioService"/> (null when the PC has no audio
/// output), launchers through the shared action model, context-panel buttons through the panel service.</summary>
public sealed class AgentCommandHandler(AudioService? audio, DeskDashboard.KvmAgent.Actions.ActionRunner actions, DeskDashboard.KvmAgent.Panels.PanelService? panels = null,
    DeskDashboard.KvmAgent.Integrations.SlackCollector? slack = null, DeskDashboard.KvmAgent.Integrations.CalendarCollector? calendar = null) : IAgentCommands
{
    private static readonly CommandResult NoAudio = new(CommandOutcome.Failed, "This PC has no audio output device.");

    public Task<CommandResult> SetVolumeAsync(int volume) => audio?.SetVolumeAsync(volume) ?? Task.FromResult(NoAudio);
    public Task<CommandResult> StepVolumeAsync(int delta) => audio?.StepVolumeAsync(delta) ?? Task.FromResult(NoAudio);
    public Task<CommandResult> SetMuteAsync(bool muted) => audio?.SetMuteAsync(muted) ?? Task.FromResult(NoAudio);
    public Task<CommandResult> ToggleMuteAsync() => audio?.ToggleMuteAsync() ?? Task.FromResult(NoAudio);

    public Task<CommandResult> LaunchAsync(string launcherId) =>
        actions.RunAsync(DeskDashboard.KvmAgent.Actions.AgentAction.Launch(launcherId));

    public Task<CommandResult> InvokeButtonAsync(string profileId, string buttonId) =>
        panels?.InvokeAsync(profileId, buttonId) ?? Task.FromResult(new CommandResult(CommandOutcome.NotActive, "Context panels aren't running on this PC."));

    public Task<CommandResult> OpenSlackAsync(string? notificationId) =>
        Task.FromResult(slack?.Open(notificationId) ?? new CommandResult(CommandOutcome.Refused, "Slack isn't set up on this PC."));

    public Task SlackSeenAsync() => slack?.SeenAsync() ?? Task.CompletedTask;

    public Task<CommandResult> JoinMeetingAsync(string eventId) =>
        Task.FromResult(calendar?.Join(eventId) ?? new CommandResult(CommandOutcome.Refused, "The calendar isn't set up on this PC."));
}
