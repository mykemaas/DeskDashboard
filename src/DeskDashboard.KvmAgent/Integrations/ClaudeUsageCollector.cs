using System.Diagnostics;
using System.Text.Json;
using DeskDashboard.Contracts;
using DeskDashboard.KvmAgent.Launchers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DeskDashboard.KvmAgent.Integrations;

/// <summary>This PC's Claude Code spend this month, kept on the PC (<c>claude-spend.json</c> beside the config).</summary>
public sealed record SpendLedger
{
    public string Month { get; init; } = "";

    /// <summary>From OpenTelemetry api_request events.</summary>
    public decimal OtelTotal { get; init; }

    public Dictionary<string, decimal> OtelDays { get; init; } = [];

    /// <summary>Each session's latest cumulative cost from the status line (the fallback when there's no telemetry).</summary>
    public Dictionary<string, decimal> StatusLineSessions { get; init; } = [];

    public bool HasOtel => OtelTotal > 0;
    public decimal StatusLineTotal => StatusLineSessions.Values.Sum();
}

/// <summary>Runs <c>claude auth status</c>; a seam for tests.</summary>
public interface IClaudeAuthProbe
{
    /// <summary>The <c>authMethod</c> (claude.ai, oauth_token, api_key, api_key_helper, third_party, none), or null if Claude Code isn't found.</summary>
    Task<string?> AuthMethodAsync(CancellationToken ct);
}

public sealed class ClaudeCliAuthProbe : IClaudeAuthProbe
{
    public static string? FindClaude()
    {
        var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin", "claude.exe");
        if (File.Exists(local)) return local;
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
            foreach (var name in new[] { "claude.exe", "claude.cmd" })
                if (File.Exists(Path.Combine(dir.Trim(), name))) return Path.Combine(dir.Trim(), name);
        return null;
    }

    public async Task<string?> AuthMethodAsync(CancellationToken ct)
    {
        if (FindClaude() is not { } exe) return null;
        try
        {
            var psi = new ProcessStartInfo(exe, "auth status") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            using var p = Process.Start(psi)!;
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(20));
            var output = await p.StandardOutput.ReadToEndAsync(cts.Token);
            await p.WaitForExitAsync(cts.Token);
            using var doc = JsonDocument.Parse(output);
            return doc.RootElement.TryGetProperty("authMethod", out var m) ? m.GetString() : null;
        }
        catch (Exception ex) when (ex is JsonException or OperationCanceledException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }
}

/// <summary>
/// This PC's Claude Code usage (plan/13-claude-code-usage.md § How the agent collects it): status line readings from
/// <c>ddstatus.exe</c>, costs from the OTLP receiver, the sign-in mode from <c>claude auth status</c> (every 10 min
/// and on a new session). Limits are account-wide, so the newest reading from any session wins; sessions count as
/// active for <see cref="ActiveFor"/>. Pushes to the Pi on change, at most every <see cref="PushInterval"/>.
/// </summary>
public sealed class ClaudeUsageCollector : IDisposable
{
    public static readonly TimeSpan ActiveFor = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan PushInterval = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan AuthInterval = TimeSpan.FromMinutes(10);

    private readonly IntegrationSettingsStore _settings;
    private readonly IClaudeAuthProbe _auth;
    private readonly Func<string, object, Task> _push;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly string _ledgerPath;
    private readonly object _gate = new();
    private readonly Dictionary<string, StatusReading> _sessions = [];

    /// <summary>Sessions seen only through telemetry (VS Code, the desktop app, headless runs: no status line).</summary>
    private readonly Dictionary<string, (string? Model, DateTimeOffset At, decimal Cost)> _otelSessions = [];
    private bool _loggedStatusLine;
    private bool _loggedOtel;
    private readonly ITimer _pushTimer;
    private ITimer? _tick;
    private StatusReading? _limits;
    private SpendLedger _ledger;
    private string? _authMethod;
    private bool _authKnown;
    private DateTimeOffset _authAt = DateTimeOffset.MinValue;
    private DateTimeOffset _lastPush = DateTimeOffset.MinValue;
    private ClaudeUsageDto? _lastSent;
    private bool _pushPending;

    public ClaudeUsageCollector(IntegrationSettingsStore settings, IClaudeAuthProbe auth, Func<string, object, Task> push,
        TimeProvider? time = null, ILogger? logger = null)
    {
        _settings = settings;
        _auth = auth;
        _push = push;
        _time = time ?? TimeProvider.System;
        _logger = logger ?? NullLogger.Instance;
        _ledgerPath = Path.Combine(settings.Directory_, "claude-spend.json");
        _ledger = LoadLedger();
        _pushTimer = _time.CreateTimer(_ => _ = FlushAsync(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _settings.Changed += (_, _) => Changed();
    }

    /// <summary>Why OpenTelemetry isn't arriving (the port is taken), shown on the panel.</summary>
    public string? OtlpProblem { get; set; }

    public void Start() => _tick = _time.CreateTimer(_ => _ = TickAsync(), null, TimeSpan.Zero, TimeSpan.FromSeconds(30));

    private async Task TickAsync()
    {
        if (_time.GetUtcNow() - _authAt >= AuthInterval) await RefreshAuthAsync();
        Changed(); // sessions age out, windows reset
    }

    public async Task RefreshAuthAsync()
    {
        _authAt = _time.GetUtcNow();
        var method = await _auth.AuthMethodAsync(CancellationToken.None);
        lock (_gate)
        {
            _authKnown = true;
            if (method != _authMethod) _logger.LogInformation("Claude Code sign-in: {Method}", method ?? "not found");
            _authMethod = method;
        }
        Changed();
    }

    /// <summary>A status line update from ddstatus.exe.</summary>
    public void OnStatusLine(byte[] json)
    {
        if (StatusReading.Parse(json, _time.GetUtcNow()) is not { } r) return;
        bool newSession;
        if (!_loggedStatusLine)
        {
            _loggedStatusLine = true;
            _logger.LogInformation("Claude Code status line readings are arriving (limits: {Limits})",
                r.FiveHour is not null || r.SevenDay is not null ? "yes" : r.Spend is not null ? "spend limit" : "not in this reading");
        }
        lock (_gate)
        {
            newSession = !_sessions.ContainsKey(r.SessionKey);
            _sessions[r.SessionKey] = r;
            if (r.FiveHour is not null || r.SevenDay is not null || r.Spend is not null) _limits = r;
            if (r.CostUsd is { } cost)
            {
                RollMonth();
                _ledger.StatusLineSessions[r.SessionKey] = cost;
                SaveLedger();
            }
        }
        if (newSession) _ = RefreshAuthAsync();
        Changed();
    }

    /// <summary>Costs from the OTLP receiver.</summary>
    public void OnApiRequests(IReadOnlyList<ApiRequestCost> costs)
    {
        if (!_loggedOtel)
        {
            _loggedOtel = true;
            _logger.LogInformation("Claude Code telemetry is arriving ({Count} request(s) in the first batch)", costs.Count);
        }
        lock (_gate)
        {
            foreach (var c in costs.Where(c => c.SessionKey is not null))
            {
                var before = _otelSessions.GetValueOrDefault(c.SessionKey!);
                _otelSessions[c.SessionKey!] = (c.Model ?? before.Model, c.At > before.At ? c.At : before.At, before.Cost + c.CostUsd);
            }
            RollMonth();
            var days = new Dictionary<string, decimal>(_ledger.OtelDays);
            var total = _ledger.OtelTotal;
            foreach (var c in costs.Where(c => c.At.ToLocalTime().ToString("yyyy-MM") == _ledger.Month))
            {
                total += c.CostUsd;
                var day = c.At.ToLocalTime().ToString("yyyy-MM-dd");
                days[day] = days.GetValueOrDefault(day) + c.CostUsd;
            }
            _ledger = _ledger with { OtelTotal = total, OtelDays = days };
            SaveLedger();
        }
        Changed();
    }

    /// <summary>What the Pi gets now.</summary>
    public ClaudeUsageDto Current()
    {
        var now = _time.GetUtcNow();
        var settings = _settings.Current.Claude;
        lock (_gate)
        {
            RollMonth();
            foreach (var old in _sessions.Where(s => now - s.Value.At > ActiveFor).Select(s => s.Key).ToList()) _sessions.Remove(old);
            foreach (var old in _otelSessions.Where(s => now - s.Value.At > ActiveFor).Select(s => s.Key).ToList()) _otelSessions.Remove(old);
            var limits = _limits;
            var mode = settings.Mode ?? (_authKnown ? MapAuth(_authMethod, limits) : limits?.FiveHour is not null ? ClaudeMode.Subscription : ClaudeMode.NotConnected);
            if (mode is ClaudeMode.Subscription && limits is { Spend: not null, FiveHour: null, SevenDay: null }) mode = ClaudeMode.GatewaySpend;
            if (!settings.Connected && !_ledger.HasOtel && mode is not ClaudeMode.NotSignedIn && settings.Mode is null) mode = ClaudeMode.NotConnected;

            SpendReading? spend = mode switch
            {
                ClaudeMode.GatewaySpend when limits?.Spend is { } g => new SpendReading(g.UsedUsd ?? 0, g.LimitUsd, g.Period ?? "", false, "gateway", g.ResetsAt),
                ClaudeMode.ApiSpend or ClaudeMode.CloudSpend => new SpendReading(
                    _ledger.HasOtel ? _ledger.OtelTotal : _ledger.StatusLineTotal,
                    settings.MonthlyBudgetUsd, _ledger.Month, true, settings.MonthlyBudgetUsd is null ? "none" : "budget",
                    TodayUsd: _ledger.HasOtel ? _ledger.OtelDays.GetValueOrDefault(now.ToLocalTime().ToString("yyyy-MM-dd")) : null),
                // A subscription without limit readings (no terminal session): this month's usage at API prices, as a guide.
                ClaudeMode.Subscription when limits?.FiveHour is null && limits?.SevenDay is null && _ledger.HasOtel => new SpendReading(
                    _ledger.OtelTotal, null, _ledger.Month, true, "api-value",
                    TodayUsd: _ledger.OtelDays.GetValueOrDefault(now.ToLocalTime().ToString("yyyy-MM-dd"))),
                _ => null,
            };
            var sessions = _sessions.Values
                .Select(s => new ClaudeSessionDto(s.SessionKey, Clip(s.Name, 80), Clip(s.Model, 64) ?? "Claude", s.ContextPercent, s.CostUsd, s.At))
                .Concat(_otelSessions.Where(o => !_sessions.ContainsKey(o.Key))
                    .Select(o => new ClaudeSessionDto(o.Key, null, Clip(o.Value.Model, 64) ?? "Claude", null, o.Value.Cost, o.Value.At)))
                .OrderByDescending(s => s.LastActivity).Take(ClaudeUsageDto.MaxSessions).ToList();
            var sources = string.Join("+", new[] { limits is not null || _sessions.Count > 0 ? "statusline" : null, _ledger.HasOtel ? "otel" : null }.Where(x => x is not null));
            var status = mode switch
            {
                ClaudeMode.NotConnected => "Connect Claude Code in the agent's editor (Integrations).",
                ClaudeMode.NotSignedIn => "Claude Code isn't signed in on this PC.",
                ClaudeMode.Subscription when limits?.FiveHour is null && limits?.SevenDay is null =>
                    "Session and week limits come from a terminal claude session's status line; VS Code and the desktop app don't show one.",
                _ when OtlpProblem is not null && mode is ClaudeMode.ApiSpend or ClaudeMode.CloudSpend && !_ledger.HasOtel => OtlpProblem,
                _ => null,
            };
            return new ClaudeUsageDto(mode, mode is ClaudeMode.CloudSpend ? "Cloud" : null, limits?.At ?? now,
                limits?.FiveHour is { } f ? new UsageWindow(f.UsedPercent, f.ResetsAt) : null,
                limits?.SevenDay is { } w ? new UsageWindow(w.UsedPercent, w.ResetsAt) : null,
                spend, sessions, sources.Length > 0 ? sources : "none", Clip(status, 200));
        }
    }

    public static ClaudeMode MapAuth(string? authMethod, StatusReading? limits) => authMethod switch
    {
        "claude.ai" or "oauth_token" => ClaudeMode.Subscription,
        "api_key" or "api_key_helper" => ClaudeMode.ApiSpend,
        "third_party" => ClaudeMode.CloudSpend,
        "none" => ClaudeMode.NotSignedIn,
        _ => limits?.FiveHour is not null || limits?.SevenDay is not null ? ClaudeMode.Subscription : ClaudeMode.NotConnected,
    };

    private static string? Clip(string? s, int max) => s is null || s.Length <= max ? s : s[..(max - 1)] + "…";

    /// <summary>Something changed: push now, or after the rest of <see cref="PushInterval"/>.</summary>
    public void Changed()
    {
        var wait = _lastPush + PushInterval - _time.GetUtcNow();
        if (wait <= TimeSpan.Zero) _ = FlushAsync();
        else lock (_gate) { if (!_pushPending) { _pushPending = true; _pushTimer.Change(wait, Timeout.InfiniteTimeSpan); } }
    }

    private async Task FlushAsync(bool force = false)
    {
        lock (_gate) _pushPending = false;
        var dto = Current();
        // AsOf moves with every reading; compare the rest, so an unchanged picture isn't resent.
        if (!force && _lastSent is not null && Same(_lastSent, dto)) return;
        _lastPush = _time.GetUtcNow();
        _lastSent = dto;
        await _push(nameof(IAgentHub.ClaudeUsage), dto);
    }

    /// <summary>After a hub (re)connect.</summary>
    public Task PublishAsync() => FlushAsync(force: true);

    private static bool Same(ClaudeUsageDto a, ClaudeUsageDto b) =>
        a with { ActiveSessions = [], AsOf = default } == b with { ActiveSessions = [], AsOf = default } &&
        a.AsOf == b.AsOf && a.ActiveSessions.SequenceEqual(b.ActiveSessions);

    private void RollMonth()
    {
        var month = _time.GetLocalNow().ToString("yyyy-MM");
        if (_ledger.Month == month) return;
        _ledger = new SpendLedger { Month = month };
        SaveLedger();
    }

    private SpendLedger LoadLedger()
    {
        try { return File.Exists(_ledgerPath) ? JsonSerializer.Deserialize<SpendLedger>(File.ReadAllText(_ledgerPath), LauncherStore.Json) ?? new() : new(); }
        catch (Exception ex) when (ex is JsonException or IOException) { return new(); }
    }

    private void SaveLedger()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_ledgerPath)!);
            File.WriteAllText(_ledgerPath + ".tmp", JsonSerializer.Serialize(_ledger, LauncherStore.Json));
            File.Move(_ledgerPath + ".tmp", _ledgerPath, overwrite: true);
        }
        catch (IOException ex) { _logger.LogDebug("Saving the spend ledger: {Error}", ex.Message); }
    }

    public void Dispose()
    {
        _tick?.Dispose();
        _pushTimer.Dispose();
    }
}
