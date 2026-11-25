using System.Text.Json.Serialization;

namespace DeskDashboard.Contracts;

/// <summary>
/// What an agent tells the Pi about its PC (plan/05-kvm-agent.md). Sent on every event and as a heartbeat; each report
/// is the PC's whole current state, so the Pi only ever needs the newest one.
/// </summary>
public sealed record KvmReport(
    string MachineId,
    string DisplayName,
    bool KeyboardPresent,
    bool MousePresent,
    bool DisplayOn,
    DateTimeOffset Timestamp,
    ReportReason Reason,
    string AgentVersion)
{
    /// <summary>The KVM's keyboard or mouse is attached to this PC right now.</summary>
    [JsonIgnore]
    public bool InputPresent => KeyboardPresent || MousePresent;

    /// <summary>Null if the report is usable, else why not.</summary>
    public string? Validate() =>
        string.IsNullOrWhiteSpace(MachineId) ? "MachineId is required." :
        MachineId.Length > 64 ? "MachineId is too long." :
        !Enum.IsDefined(Reason) ? "Unknown reason." :
        null;
}

/// <summary>Why a report was sent.</summary>
public enum ReportReason { Startup, Change, Heartbeat, DisplayOff, DisplayOn, Suspend, Resume, Shutdown }

/// <summary>A PC's power state as the Pi works it out (plan/04-widgets.md § KVM).</summary>
public enum MachinePowerState { Offline, Awake, DisplayOff, Asleep }

/// <summary>How sure the Pi is about which PC is selected.</summary>
public enum SelectionConfidence
{
    /// <summary>Exactly one online PC reports the keyboard or mouse.</summary>
    Confirmed,

    /// <summary>No PC reports them, but one online PC reports them absent and the other is offline (asleep or off).</summary>
    Inferred,

    /// <summary>Both PCs report them (e.g. a second keyboard plugged straight into one PC); the most recent change wins.</summary>
    Ambiguous,

    /// <summary>Nothing to go on.</summary>
    Unknown,
}

/// <summary>How an agent last reached the Pi.</summary>
public enum AgentConnection { None, Http, Hub }

/// <summary>One PC as the panel, the admin site and the agents' tray icons see it.</summary>
public sealed record MachineStateDto(
    string Id,
    string DisplayName,
    string Accent,
    int Port,
    bool Online,
    MachinePowerState Power,
    bool KeyboardPresent,
    bool MousePresent,
    DateTimeOffset? LastReportAt,
    ReportReason? LastReason,
    string? AgentVersion,
    AgentConnection Connection);

/// <summary>The whole KVM picture: <c>GET /api/v1/kvm/state</c>, and pushed to agents on every change.</summary>
public sealed record KvmStateDto(
    string? SelectedMachineId,
    SelectionConfidence Confidence,
    string? SwitchingTo,
    IReadOnlyList<MachineStateDto> Machines,
    DateTimeOffset AsOf);

public enum SwitchOutcome
{
    /// <summary>The target PC was confirmed selected after the pulse(s).</summary>
    Confirmed,

    /// <summary>The target was already selected and confirmed; no pulse.</summary>
    AlreadySelected,

    /// <summary>Pulsed, but no confirmation arrived in time. No more pulses were sent.</summary>
    Unconfirmed,

    /// <summary>Not attempted (unknown machine, another switch in progress, no switch hardware).</summary>
    Refused,
}

/// <summary>The result of a select or toggle request.</summary>
public sealed record SwitchResult(SwitchOutcome Outcome, string? MachineId, int Pulses, double? ConfirmMilliseconds, string? Message);
