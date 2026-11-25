using System.Collections.Concurrent;
using DeskDashboard.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DeskDashboard.Core.ContextPanels;

public enum ContextPanelWidth
{
    /// <summary>Everything but the clock (the default).</summary>
    Wide,

    /// <summary>The right half.</summary>
    Half,

    /// <summary>The whole screen.</summary>
    Full,
}

/// <summary>Display-only settings for context panels (plan/11-context-panels.md § Panel UI; the admin site edits them).</summary>
public sealed class ContextPanelOptions
{
    public const string SectionName = "ContextPanels";

    /// <summary>False: never show panels (the PCs still report their profiles).</summary>
    public bool Enabled { get; set; } = true;

    public ContextPanelWidth Width { get; set; } = ContextPanelWidth.Wide;

    /// <summary>False: an arriving panel shows only its edge tab; tap it to open the panel.</summary>
    public bool AutoShow { get; set; } = true;
}

/// <summary>
/// Each PC's active context profile, as its agent last reported it (plan/11 § Where things live). Matching happens on
/// the PC; this only holds the result. A PC that goes offline has no active profile.
/// </summary>
public sealed class ContextPanelState(ILogger<ContextPanelState>? logger = null)
{
    private readonly ConcurrentDictionary<string, PanelProfileDto> _active = new(StringComparer.OrdinalIgnoreCase);
    private readonly ILogger _logger = logger ?? (ILogger)NullLogger.Instance;

    /// <summary>Raised (on any thread) with the machine id whose active profile changed.</summary>
    public event EventHandler<string>? Changed;

    public PanelProfileDto? Get(string machineId) => _active.TryGetValue(machineId, out var p) ? p : null;

    public IReadOnlyDictionary<string, PanelProfileDto> All => new Dictionary<string, PanelProfileDto>(_active, StringComparer.OrdinalIgnoreCase);

    /// <summary>Returns null, or why the update was rejected.</summary>
    public string? Set(string machineId, ActiveProfileDto active)
    {
        if (active.Validate() is { } problem) return problem;
        var before = Get(machineId);
        if (active.Profile is null)
        {
            if (!_active.TryRemove(machineId, out _)) return null;
            _logger.LogInformation("{Machine}: no active profile", machineId);
        }
        else
        {
            if (before is not null && Same(before, active.Profile)) return null;
            _active[machineId] = active.Profile;
            _logger.LogInformation("{Machine}: profile {Profile} active", machineId, active.Profile.Id);
        }
        Changed?.Invoke(this, machineId);
        return null;
    }

    /// <summary>The PC went offline: its profile can't be acted on.</summary>
    public void Clear(string machineId) => Set(machineId, ActiveProfileDto.None);

    private static bool Same(PanelProfileDto a, PanelProfileDto b) =>
        a.Id == b.Id && a.Name == b.Name && a.HeaderNote == b.HeaderNote && a.Hint == b.Hint &&
        a.NotifyWhenNotSelected == b.NotifyWhenNotSelected &&
        a.Groups.Count == b.Groups.Count &&
        a.Groups.Zip(b.Groups).All(p => p.First.Name == p.Second.Name && p.First.Buttons.SequenceEqual(p.Second.Buttons));
}
