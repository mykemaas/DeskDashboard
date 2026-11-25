using System.Text.Json;
using System.Text.Json.Serialization;
using DeskDashboard.Contracts;
using DeskDashboard.Core.Settings;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace DeskDashboard.Core.Kvm;

public interface IKvmState
{
    /// <summary>The current picture. A new instance after every change.</summary>
    KvmStateDto Current { get; }

    /// <summary>Raised (on any thread) when <see cref="Current"/> changes, apart from report times.</summary>
    event EventHandler<KvmStateDto>? Changed;
}

/// <summary>
/// Which PC has the KVM's keyboard and mouse, and each PC's power state, from the agents' reports
/// (plan/04-widgets.md § KVM). Every report is the PC's whole state, so only the newest per PC is kept.
/// </summary>
/// <remarks>
/// <para><b>Online:</b> a hub connection, or a report within <see cref="KvmOptions.StaleAfterSeconds"/> that wasn't
/// <see cref="ReportReason.Shutdown"/> and wasn't followed by a hub disconnect.</para>
/// <para><b>Power:</b> offline → <see cref="MachinePowerState.Offline"/>, except that a PC whose last report was
/// <see cref="ReportReason.Suspend"/> stays <see cref="MachinePowerState.Asleep"/> (an S3-asleep PC is always silent).
/// Online → <see cref="MachinePowerState.DisplayOff"/> or <see cref="MachinePowerState.Awake"/> from the report's
/// <c>DisplayOn</c>.</para>
/// <para><b>Selection:</b> one online PC with input present → confirmed; several → the most recent to gain input,
/// ambiguous; none, with an online PC reporting input absent and exactly one PC offline → that PC, inferred; otherwise
/// unknown, still carrying the last known PC so the panel can show it as unconfirmed.</para>
/// </remarks>
public sealed class KvmStateService : IKvmState, IDisposable
{
    public const string StateFileName = "kvm-state.json";
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(5);
    private static readonly JsonSerializerOptions FileJson = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
        WriteIndented = true,
    };

    private readonly IOptionsMonitor<KvmOptions> _options;
    private readonly ILogger _logger;
    private readonly TimeProvider _time;
    private readonly string? _statePath;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly ITimer _timer;
    private readonly IDisposable? _onChange;
    private string? _lastSelected;
    private string? _switchingTo;
    private string? _persistedSignature;
    private KvmStateDto _current;

    public KvmStateService(
        IOptionsMonitor<KvmOptions> options,
        IOptions<StorageOptions>? storage = null,
        ILogger<KvmStateService>? logger = null,
        TimeProvider? time = null)
    {
        _options = options;
        _logger = logger ?? (ILogger)NullLogger.Instance;
        _time = time ?? TimeProvider.System;
        _statePath = storage is null ? null : Path.Combine(storage.Value.DataDir, StateFileName);
        lock (_gate)
        {
            SyncMachines(options.CurrentValue);
            Load();
            _current = Compute();
            _persistedSignature = PersistSignature(_current);
        }
        _onChange = options.OnChange(o => Update(() => SyncMachines(o)));
        _timer = _time.CreateTimer(_ => Update(null), null, Tick, Tick);
    }

    public KvmStateDto Current
    {
        get { lock (_gate) return _current; }
    }

    public event EventHandler<KvmStateDto>? Changed;

    /// <summary>True if <paramref name="machineId"/> is one of the configured PCs.</summary>
    public bool IsKnown(string machineId)
    {
        lock (_gate) return _entries.ContainsKey(machineId);
    }

    /// <summary>Takes a report from an agent. Returns null, or why it was rejected.</summary>
    public string? Accept(KvmReport report, AgentConnection via)
    {
        if (report.Validate() is { } problem) return problem;
        string? error = null;
        Update(() =>
        {
            if (!_entries.TryGetValue(report.MachineId, out var e))
            {
                error = $"Unknown machine '{report.MachineId}'.";
                return;
            }
            var now = _time.GetUtcNow();
            var hadInput = e.Online(now, StaleAfter) && e.Report?.InputPresent == true;
            e.Report = report;
            e.ReceivedAt = now;
            e.Connection = via == AgentConnection.None ? e.Connection : via;
            if (report.InputPresent && (!hadInput || report.Reason == ReportReason.Change)) e.InputSince = now;
        });
        if (error is null && report.Reason is not ReportReason.Heartbeat)
            _logger.LogInformation("KVM report from {Machine}: {Reason}, input {Input}, display {Display} ({Via})",
                report.MachineId, report.Reason, report.InputPresent ? "present" : "absent", report.DisplayOn ? "on" : "off", via);
        return error;
    }

    /// <summary>An agent's hub connection opened. Several at once are counted (an agent restarting, say).</summary>
    public void AgentConnected(string machineId) => Update(() =>
    {
        if (!_entries.TryGetValue(machineId, out var e)) return;
        e.HubConnections++;
        e.Connection = AgentConnection.Hub;
    });

    /// <summary>An agent's hub connection closed: offline at once unless another connection or a newer report remains.</summary>
    public void AgentDisconnected(string machineId) => Update(() =>
    {
        if (!_entries.TryGetValue(machineId, out var e) || e.HubConnections == 0) return;
        e.HubConnections--;
        if (e.HubConnections == 0) e.DisconnectedAt = _time.GetUtcNow();
    });

    /// <summary>Set by the switch service while a press is waiting for confirmation (null when done).</summary>
    public void SetSwitching(string? machineId) => Update(() => _switchingTo = machineId);

    private TimeSpan StaleAfter => TimeSpan.FromSeconds(_options.CurrentValue.StaleAfterSeconds);

    private void Update(Action? mutate)
    {
        KvmStateDto? changed = null;
        lock (_gate)
        {
            mutate?.Invoke();
            var next = Compute();
            if (!SameState(next, _current)) changed = next;
            _current = next;
            var signature = PersistSignature(next);
            if (signature != _persistedSignature)
            {
                _persistedSignature = signature;
                Save();
            }
        }
        if (changed is not null) Changed?.Invoke(this, changed);
    }

    private KvmStateDto Compute()
    {
        var now = _time.GetUtcNow();
        var stale = StaleAfter;
        var machines = _options.CurrentValue.Machines
            .Where(m => _entries.ContainsKey(m.Id))
            .DistinctBy(m => m.Id, StringComparer.OrdinalIgnoreCase)
            .Select(m => (Config: m, Entry: _entries[m.Id]))
            .ToList();

        var online = machines.Where(x => x.Entry.Online(now, stale)).ToList();
        var candidates = online.Where(x => x.Entry.Report!.InputPresent).ToList();
        var offline = machines.Count - online.Count;

        (string? Id, SelectionConfidence Confidence) selection = candidates.Count switch
        {
            1 => (candidates[0].Config.Id, SelectionConfidence.Confirmed),
            > 1 => (candidates.MaxBy(x => x.Entry.InputSince)!.Config.Id, SelectionConfidence.Ambiguous),
            _ when online.Count > 0 && offline == 1 => (machines.Single(x => !x.Entry.Online(now, stale)).Config.Id, SelectionConfidence.Inferred),
            _ => (_lastSelected, SelectionConfidence.Unknown),
        };
        if (selection.Confidence != SelectionConfidence.Unknown) _lastSelected = selection.Id;

        return new KvmStateDto(
            selection.Id,
            selection.Confidence,
            _switchingTo,
            machines.Select(x => x.Entry.ToDto(x.Config, now, stale)).ToList(),
            now);
    }

    /// <summary>Equal apart from <c>AsOf</c> and report times (so heartbeats don't redraw anything).</summary>
    internal static bool SameState(KvmStateDto a, KvmStateDto b) =>
        a.SelectedMachineId == b.SelectedMachineId && a.Confidence == b.Confidence && a.SwitchingTo == b.SwitchingTo &&
        a.Machines.Count == b.Machines.Count &&
        a.Machines.Zip(b.Machines).All(p => p.First with { LastReportAt = null } == p.Second with { LastReportAt = null });

    /// <summary>What's worth a disk write: selection, power and presence, not heartbeats.</summary>
    private static string PersistSignature(KvmStateDto s) =>
        $"{s.SelectedMachineId}|{s.Confidence}|" + string.Join(';', s.Machines.Select(m =>
            $"{m.Id},{m.Online},{m.Power},{m.KeyboardPresent},{m.MousePresent},{m.AgentVersion},{m.LastReason}"));

    private void SyncMachines(KvmOptions options)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in options.Machines)
        {
            if (string.IsNullOrWhiteSpace(m.Id) || !ids.Add(m.Id))
            {
                _logger.LogWarning("Ignoring KVM machine with a missing or duplicate id '{Id}'", m.Id);
                continue;
            }
            if (!_entries.ContainsKey(m.Id)) _entries[m.Id] = new Entry();
        }
        foreach (var gone in _entries.Keys.Where(k => !ids.Contains(k)).ToList()) _entries.Remove(gone);
    }

    private void Load()
    {
        if (_statePath is null || !File.Exists(_statePath)) return;
        try
        {
            var saved = JsonSerializer.Deserialize<Persisted>(File.ReadAllText(_statePath), FileJson);
            if (saved is null) return;
            _lastSelected = saved.Selected is { } s && _entries.ContainsKey(s) ? s : null;
            foreach (var (id, m) in saved.Machines ?? [])
            {
                if (!_entries.TryGetValue(id, out var e) || m.Report is null) continue;
                e.Report = m.Report;
                e.ReceivedAt = m.ReceivedAt;
            }
            _logger.LogInformation("KVM state loaded from {Path} (last selected: {Selected})", _statePath, _lastSelected ?? "unknown");
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Ignoring an unreadable {Path}", _statePath);
        }
    }

    private void Save()
    {
        if (_statePath is null) return;
        try
        {
            var saved = new Persisted(_lastSelected, _entries
                .Where(kv => kv.Value.Report is not null)
                .ToDictionary(kv => kv.Key, kv => new PersistedMachine(kv.Value.Report!, kv.Value.ReceivedAt!.Value)));
            Directory.CreateDirectory(Path.GetDirectoryName(_statePath)!);
            var tmp = _statePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(saved, FileJson));
            File.Move(tmp, _statePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Couldn't write {Path}", _statePath);
        }
    }

    public void Dispose()
    {
        _timer.Dispose();
        _onChange?.Dispose();
    }

    private sealed record Persisted(string? Selected, Dictionary<string, PersistedMachine>? Machines);

    private sealed record PersistedMachine(KvmReport Report, DateTimeOffset ReceivedAt);

    private sealed class Entry
    {
        public KvmReport? Report;
        public DateTimeOffset? ReceivedAt;
        public DateTimeOffset? DisconnectedAt;
        public DateTimeOffset InputSince;
        public int HubConnections;
        public AgentConnection Connection;

        public bool Online(DateTimeOffset now, TimeSpan staleAfter)
        {
            // Suspend and Shutdown are the PC saying goodbye: offline at once, not 45 s later.
            if (Report is null || Report.Reason is ReportReason.Shutdown or ReportReason.Suspend) return false;
            if (HubConnections > 0) return true;
            if (ReceivedAt is not { } at || now - at > staleAfter) return false;
            return DisconnectedAt is not { } gone || at > gone;
        }

        public MachinePowerState Power(DateTimeOffset now, TimeSpan staleAfter) =>
            Report?.Reason == ReportReason.Suspend ? MachinePowerState.Asleep :
            !Online(now, staleAfter) ? MachinePowerState.Offline :
            Report!.DisplayOn ? MachinePowerState.Awake : MachinePowerState.DisplayOff;

        public MachineStateDto ToDto(KvmMachine config, DateTimeOffset now, TimeSpan staleAfter)
        {
            var online = Online(now, staleAfter);
            return new MachineStateDto(
                config.Id,
                string.IsNullOrWhiteSpace(config.DisplayName) ? config.Id : config.DisplayName,
                config.Accent,
                config.Port,
                online,
                Power(now, staleAfter),
                online && Report!.KeyboardPresent,
                online && Report!.MousePresent,
                ReceivedAt,
                Report?.Reason,
                Report?.AgentVersion,
                online ? Connection : AgentConnection.None);
        }
    }
}
