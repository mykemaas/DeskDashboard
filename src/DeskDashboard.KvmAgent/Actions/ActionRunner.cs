using DeskDashboard.Contracts;
using DeskDashboard.KvmAgent.Audio;

namespace DeskDashboard.KvmAgent.Actions;

/// <summary>Sends keys and text to the foreground window.</summary>
public interface IInputSender
{
    void SendChord(KeyChord chord, bool scanCodes);
    Task TypeAsync(string text, int charDelayMs, bool scanCodes, CancellationToken ct);
}

/// <summary>Runs a launcher by id from the PC's own list (the security boundary: unknown ids are refused).</summary>
public interface ILauncherRunner
{
    Task<CommandResult> LaunchAsync(string launcherId, CancellationToken ct);
}

/// <summary>Opens a URL with the default handler.</summary>
public interface IUrlOpener
{
    CommandResult Open(string url);
}

/// <summary>Carries out an <see cref="AgentAction"/>; every action ends in a <see cref="CommandResult"/>, never an exception.</summary>
public sealed class ActionRunner(ILauncherRunner launchers, IInputSender input, IUrlOpener urls, AudioService? audio)
{
    private static readonly CommandResult NoAudio = new(CommandOutcome.Failed, "This PC has no audio output device.");

    public async Task<CommandResult> RunAsync(AgentAction action, CancellationToken ct = default)
    {
        try
        {
            switch (action.Kind)
            {
                case ActionKind.Launch:
                    return await launchers.LaunchAsync(action.Value, ct);
                case ActionKind.Url:
                    return urls.Open(action.Value);
                case ActionKind.Keys:
                    var chords = KeyChord.ParseSequence(action.Value)!;
                    for (var i = 0; i < chords.Count; i++)
                    {
                        if (i > 0 && action.Options.DelayMs > 0) await Task.Delay(action.Options.DelayMs, ct);
                        input.SendChord(chords[i], action.Options.UseScanCodes);
                    }
                    return CommandResult.Done;
                case ActionKind.Text:
                    await input.TypeAsync(action.Value, action.Options.CharDelayMs, action.Options.UseScanCodes, ct);
                    return CommandResult.Done;
                case ActionKind.Chat:
                    // Enter → text → Enter (plan/11 § Action types): game cheat codes and console commands.
                    input.SendChord(KeyChord.Parse(action.Options.OpenKey) ?? KeyChord.Parse("Enter")!, action.Options.UseScanCodes);
                    await Task.Delay(action.Options.OpenDelayMs, ct);
                    await input.TypeAsync(action.Value, action.Options.CharDelayMs, action.Options.UseScanCodes, ct);
                    input.SendChord(KeyChord.Parse(action.Options.SubmitKey) ?? KeyChord.Parse("Enter")!, action.Options.UseScanCodes);
                    return CommandResult.Done;
                case ActionKind.Volume:
                    if (audio is null) return NoAudio;
                    AgentAction.TryVolume(action.Value, out var amount, out var isStep);
                    return isStep ? await audio.StepVolumeAsync(amount) : await audio.SetVolumeAsync(amount);
                case ActionKind.Mute:
                    if (audio is null) return NoAudio;
                    return action.Value.ToLowerInvariant() switch
                    {
                        "on" => await audio.SetMuteAsync(true),
                        "off" => await audio.SetMuteAsync(false),
                        _ => await audio.ToggleMuteAsync(),
                    };
                case ActionKind.Multi:
                    foreach (var step in action.Steps)
                    {
                        var r = await RunAsync(step, ct);
                        if (!r.Ok) return r; // stop at the first failure
                        if (action.Options.DelayMs > 0) await Task.Delay(action.Options.DelayMs, ct);
                    }
                    return CommandResult.Done;
                default:
                    return new CommandResult(CommandOutcome.Refused, $"Unknown action {action.Kind}.");
            }
        }
        catch (OperationCanceledException)
        {
            return new CommandResult(CommandOutcome.Failed, "Cancelled.");
        }
        catch (Exception ex)
        {
            return new CommandResult(CommandOutcome.Failed, ex.Message);
        }
    }
}
