using System.Collections.Concurrent;
using DeskDashboard.Contracts;
using DeskDashboard.Core.Settings;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace DeskDashboard.Core.PcControl;

/// <summary>What the Pi knows about one PC's controls: its volume and its launchers (plan/04-widgets.md § PC Controls).</summary>
public sealed record PcControlSnapshot(string MachineId, AudioStateDto? Audio, IReadOnlyList<LauncherDto> Launchers);

/// <summary>
/// The latest volume and launcher list pushed by each PC's agent, and the launcher icons, cached on disk by hash in
/// <c>&lt;DataDir&gt;/icons</c> so they survive restarts and are sent once. Fed by the agent hub; read by the PC
/// Controls widget and the admin page.
/// </summary>
public sealed class PcControlState
{
    public const string IconFolderName = "icons";

    private readonly ConcurrentDictionary<string, PcControlSnapshot> _machines = new(StringComparer.OrdinalIgnoreCase);
    private readonly string? _iconDir;
    private readonly ILogger _logger;

    public PcControlState(IOptions<StorageOptions>? storage = null, ILogger<PcControlState>? logger = null)
    {
        _iconDir = storage is null ? null : Path.Combine(storage.Value.DataDir, IconFolderName);
        _logger = logger ?? (ILogger)NullLogger.Instance;
    }

    /// <summary>Raised (on any thread) with the machine id whose audio or launchers changed.</summary>
    public event EventHandler<string>? Changed;

    /// <summary>Raised when a new icon arrives (tiles waiting for it can redraw).</summary>
    public event EventHandler<string>? IconAdded;

    public PcControlSnapshot Get(string machineId) =>
        _machines.TryGetValue(machineId, out var s) ? s : new PcControlSnapshot(machineId, null, []);

    /// <summary>Returns null, or why the update was rejected.</summary>
    public string? SetAudio(string machineId, AudioStateDto audio)
    {
        if (audio.Validate() is { } problem) return problem;
        var before = Get(machineId);
        if (before.Audio == audio) return null;
        _machines[machineId] = before with { Audio = audio };
        Changed?.Invoke(this, machineId);
        return null;
    }

    public string? SetLaunchers(string machineId, LauncherListDto list)
    {
        if (list.Validate() is { } problem) return problem;
        var before = Get(machineId);
        if (before.Launchers.SequenceEqual(list.Launchers)) return null;
        _machines[machineId] = before with { Launchers = list.Launchers.ToList() };
        _logger.LogInformation("{Machine} has {Count} launcher(s)", machineId, list.Launchers.Count);
        Changed?.Invoke(this, machineId);
        return null;
    }

    /// <summary>Forgets a PC's audio state (it went offline), keeping its launchers so the panel layout doesn't jump.</summary>
    public void ClearAudio(string machineId)
    {
        if (!_machines.TryGetValue(machineId, out var s) || s.Audio is null) return;
        _machines[machineId] = s with { Audio = null };
        Changed?.Invoke(this, machineId);
    }

    public string? AddIcon(IconDto icon)
    {
        if (icon.Validate() is { } problem) return problem;
        if (_iconDir is null || HasIcon(icon.Hash)) return null;
        try
        {
            Directory.CreateDirectory(_iconDir);
            var path = IconPath(icon.Hash)!;
            File.WriteAllBytes(path + ".tmp", icon.Png);
            File.Move(path + ".tmp", path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Couldn't cache icon {Hash}", icon.Hash);
            return "Couldn't store the icon.";
        }
        IconAdded?.Invoke(this, icon.Hash);
        return null;
    }

    public bool HasIcon(string hash) => IconPath(hash) is { } p && File.Exists(p);

    /// <summary>The cached PNG's path, or null for a bad hash or when there's no data dir.</summary>
    public string? IconPath(string hash) =>
        _iconDir is not null && IconDto.IsHash(hash) ? Path.Combine(_iconDir, hash + ".png") : null;
}
