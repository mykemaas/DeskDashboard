using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DeskDashboard.KvmAgent.Integrations;

public sealed record LimitWindow(double UsedPercent, DateTimeOffset ResetsAt);

public sealed record SpendLimit(double? UsedPercent, decimal? UsedUsd, decimal? LimitUsd, string? Period, DateTimeOffset? ResetsAt);

/// <summary>
/// One status line update from Claude Code (plan/13-claude-code-usage.md § What Claude Code exposes). Every field is
/// optional: missing or unknown fields just mean "no reading". <see cref="SessionKey"/> is a hash; the id stays here.
/// </summary>
public sealed record StatusReading(
    string SessionKey,
    string? Name,
    string? Model,
    double? ContextPercent,
    decimal? CostUsd,
    LimitWindow? FiveHour,
    LimitWindow? SevenDay,
    SpendLimit? Spend,
    DateTimeOffset At)
{
    /// <summary>Parses the status line JSON, or null if it isn't one (no session id).</summary>
    public static StatusReading? Parse(ReadOnlySpan<byte> json, DateTimeOffset at)
    {
        try
        {
            using var doc = JsonDocument.Parse(json.ToArray());
            var r = doc.RootElement;
            if (Str(r, "session_id") is not { Length: > 0 } id) return null;
            var model = r.TryGetProperty("model", out var m)
                ? m.ValueKind == JsonValueKind.Object ? Str(m, "display_name") ?? Str(m, "id") : m.ValueKind == JsonValueKind.String ? m.GetString() : null
                : null;
            LimitWindow? FiveOrSeven(string name) =>
                r.TryGetProperty("rate_limits", out var rl) && rl.ValueKind == JsonValueKind.Object && rl.TryGetProperty(name, out var w) &&
                Num(w, "used_percentage") is { } pct && Epoch(w, "resets_at") is { } reset
                    ? new LimitWindow(pct, reset) : null;
            SpendLimit? spend = null;
            if (r.TryGetProperty("rate_limits", out var limits) && limits.ValueKind == JsonValueKind.Object &&
                limits.TryGetProperty("spend_limit", out var s) && s.ValueKind == JsonValueKind.Object)
            {
                spend = new SpendLimit(Num(s, "used_percentage"), Money(s, "used_usd"), Money(s, "limit_usd"), Str(s, "period"), Epoch(s, "resets_at"));
            }
            return new StatusReading(
                Key(id),
                Str(r, "session_name"),
                model,
                r.TryGetProperty("context_window", out var cw) ? Num(cw, "used_percentage") : null,
                r.TryGetProperty("cost", out var c) ? Money(c, "total_cost_usd") : null,
                FiveOrSeven("five_hour"),
                FiveOrSeven("seven_day"),
                spend,
                at);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The first 12 hex characters of the id's SHA-256: enough to tell sessions apart, not to find them.</summary>
    public static string Key(string sessionId) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(sessionId)))[..12];

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static double? Num(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    private static decimal? Money(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out var d) ? d : null;

    /// <summary>Epoch seconds (the documented form), or an ISO date for good measure.</summary>
    private static DateTimeOffset? Epoch(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var secs)) return DateTimeOffset.FromUnixTimeSeconds(secs);
        return v.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(v.GetString(), out var d) ? d : null;
    }
}

/// <summary>
/// The named pipe <c>ddstatus.exe</c> writes to (<c>DeskDashboard.ClaudeStatus.&lt;user&gt;</c>, current user only).
/// Several instances listen at once, so there's always one waiting: the relay doesn't wait for a busy pipe.
/// </summary>
public sealed class StatusPipeServer(Action<byte[]> received, ILogger? logger = null, string? pipeName = null) : IDisposable
{
    public const int Instances = 4;
    public static string PipeName => "DeskDashboard.ClaudeStatus." + Environment.UserName;

    private readonly CancellationTokenSource _stop = new();
    private readonly ILogger _logger = logger ?? NullLogger.Instance;

    public void Start()
    {
        for (var i = 0; i < Instances; i++) _ = Task.Run(ListenAsync);
    }

    private async Task ListenAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(pipeName ?? PipeName, PipeDirection.In, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(_stop.Token);
                using var ms = new MemoryStream();
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(2));
                await server.CopyToAsync(ms, timeout.Token);
                if (ms.Length is > 0 and <= 1024 * 1024) received(ms.ToArray());
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogDebug("Status pipe: {Error}", ex.Message);
                await Task.Delay(200);
            }
        }
    }

    public void Dispose() => _stop.Cancel();
}
