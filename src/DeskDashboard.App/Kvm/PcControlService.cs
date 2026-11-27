using System.Collections.Concurrent;
using DeskDashboard.Contracts;
using DeskDashboard.Core.Kvm;
using DeskDashboard.Core.PcControl;
using Microsoft.AspNetCore.SignalR;

namespace DeskDashboard.App.Kvm;

/// <summary>Which hub connections each PC has open (newest last). Fed by <see cref="AgentHub"/>.</summary>
public sealed class AgentConnections
{
    private readonly ConcurrentDictionary<string, List<string>> _byMachine = new(StringComparer.OrdinalIgnoreCase);

    public void Add(string machineId, string connectionId)
    {
        var list = _byMachine.GetOrAdd(machineId, _ => []);
        lock (list) list.Add(connectionId);
    }

    public void Remove(string machineId, string connectionId)
    {
        if (!_byMachine.TryGetValue(machineId, out var list)) return;
        lock (list) list.Remove(connectionId);
    }

    /// <summary>The newest connection: after an agent restart the old one may linger until it times out.</summary>
    public string? Newest(string machineId)
    {
        if (!_byMachine.TryGetValue(machineId, out var list)) return null;
        lock (list) return list.Count > 0 ? list[^1] : null;
    }
}

/// <summary>
/// Sends the panel's and admin site's commands to a PC's agent as SignalR client results (Phase 4.5) and returns the
/// PC's own <see cref="CommandResult"/>. Offline or unconnected → <see cref="CommandOutcome.Offline"/> at once; no answer
/// within <see cref="Timeout"/> → <see cref="CommandOutcome.Timeout"/>.
/// </summary>
public sealed class PcControlService(
    IHubContext<AgentHub, IAgentClient> hub,
    AgentConnections connections,
    IKvmState kvm,
    PcControlState state,
    ILogger<PcControlService> logger) : IPcControl
{
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(5);

    public string? DefaultTarget
    {
        get
        {
            var s = kvm.Current;
            return s.Confidence is SelectionConfidence.Confirmed or SelectionConfidence.Inferred ? s.SelectedMachineId : null;
        }
    }

    public event EventHandler<string>? Changed
    {
        add => state.Changed += value;
        remove => state.Changed -= value;
    }

    public PcControlSnapshot Get(string machineId) => state.Get(machineId);

    public string? IconPath(string hash) => state.HasIcon(hash) ? state.IconPath(hash) : null;

    public Task<CommandResult> SetVolumeAsync(string? machineId, int volume, CancellationToken ct = default) =>
        SendAsync(machineId, $"volume {volume}", c => c.SetVolume(Math.Clamp(volume, 0, 100)), ct);

    public Task<CommandResult> StepVolumeAsync(string? machineId, int delta, CancellationToken ct = default) =>
        SendAsync(machineId, $"volume {delta:+#;-#;0}", c => c.StepVolume(Math.Clamp(delta, -100, 100)), ct);

    public Task<CommandResult> SetMuteAsync(string? machineId, bool muted, CancellationToken ct = default) =>
        SendAsync(machineId, muted ? "mute" : "unmute", c => c.SetMute(muted), ct);

    public Task<CommandResult> ToggleMuteAsync(string? machineId, CancellationToken ct = default) =>
        SendAsync(machineId, "toggle mute", c => c.ToggleMute(), ct);

    public Task<CommandResult> LaunchAsync(string? machineId, string launcherId, CancellationToken ct = default) =>
        SendAsync(machineId, $"launch {launcherId}", c => c.Launch(launcherId), ct, log: true);

    public Task<CommandResult> InvokeButtonAsync(string? machineId, string profileId, string buttonId, CancellationToken ct = default) =>
        SendAsync(machineId, $"panel {profileId}/{buttonId}", c => c.InvokeButton(profileId, buttonId), ct, log: true);

    public Task<CommandResult> OpenSlackAsync(string machineId, string? notificationId, CancellationToken ct = default) =>
        SendAsync(machineId, "open Slack", c => c.OpenSlack(notificationId), ct, log: true);

    public Task<CommandResult> JoinMeetingAsync(string machineId, string eventId, CancellationToken ct = default) =>
        SendAsync(machineId, "join meeting", c => c.JoinMeeting(eventId), ct, log: true);

    public async Task SlackSeenAsync()
    {
        try { await hub.Clients.All.SlackSeen(); }
        catch (Exception ex) { logger.LogWarning("Couldn't tell the PCs Slack was seen: {Error}", ex.Message); }
    }

    private async Task<CommandResult> SendAsync(string? machineId, string what, Func<IAgentClient, Task<CommandResult>> call,
        CancellationToken ct, bool log = false)
    {
        var target = machineId ?? DefaultTarget;
        if (target is null) return new CommandResult(CommandOutcome.Offline, "No PC has the KVM right now.");
        var machine = kvm.Current.Machines.FirstOrDefault(m => string.Equals(m.Id, target, StringComparison.OrdinalIgnoreCase));
        if (machine is null) return new CommandResult(CommandOutcome.Refused, $"Unknown PC '{target}'.");
        if (!machine.Online || connections.Newest(machine.Id) is not { } connection)
            return new CommandResult(CommandOutcome.Offline, $"{machine.DisplayName} is {(machine.Power == MachinePowerState.Asleep ? "asleep" : "offline")}.");

        try
        {
            var answer = call(hub.Clients.Client(connection));
            var finished = await Task.WhenAny(answer, Task.Delay(Timeout, ct));
            if (finished != answer)
            {
                ct.ThrowIfCancellationRequested();
                logger.LogWarning("{Machine} didn't answer '{What}' within {Seconds} s", machine.Id, what, Timeout.TotalSeconds);
                _ = answer.ContinueWith(t => _ = t.Exception, TaskScheduler.Default); // observe a late failure
                return new CommandResult(CommandOutcome.Timeout, $"{machine.DisplayName} didn't answer.");
            }
            var result = await answer;
            if (log || !result.Ok)
                logger.LogInformation("{Machine} {What}: {Outcome}{Message}", machine.Id, what, result.Outcome, result.Message is { } m ? $" ({m})" : "");
            return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // The connection went away mid-call, or an old agent without this command.
            logger.LogWarning("{Machine} '{What}' failed: {Error}", machine.Id, what, ex.Message);
            return new CommandResult(CommandOutcome.Failed, $"{machine.DisplayName}: {ex.Message}");
        }
    }
}
