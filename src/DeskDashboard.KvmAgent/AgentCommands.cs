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
}

/// <summary>The agent's command handlers: volume through <see cref="AudioService"/> (null when the PC has no audio
/// output), launchers through the shared action model.</summary>
public sealed class AgentCommandHandler(AudioService? audio, DeskDashboard.KvmAgent.Actions.ActionRunner actions) : IAgentCommands
{
    private static readonly CommandResult NoAudio = new(CommandOutcome.Failed, "This PC has no audio output device.");

    public Task<CommandResult> SetVolumeAsync(int volume) => audio?.SetVolumeAsync(volume) ?? Task.FromResult(NoAudio);
    public Task<CommandResult> StepVolumeAsync(int delta) => audio?.StepVolumeAsync(delta) ?? Task.FromResult(NoAudio);
    public Task<CommandResult> SetMuteAsync(bool muted) => audio?.SetMuteAsync(muted) ?? Task.FromResult(NoAudio);
    public Task<CommandResult> ToggleMuteAsync() => audio?.ToggleMuteAsync() ?? Task.FromResult(NoAudio);

    public Task<CommandResult> LaunchAsync(string launcherId) =>
        actions.RunAsync(DeskDashboard.KvmAgent.Actions.AgentAction.Launch(launcherId));
}
