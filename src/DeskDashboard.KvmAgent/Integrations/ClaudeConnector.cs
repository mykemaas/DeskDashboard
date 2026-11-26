using System.Text.Json;
using System.Text.Json.Nodes;

namespace DeskDashboard.KvmAgent.Integrations;

/// <summary>What Connect found and did.</summary>
public sealed record ConnectResult(bool Ok, string Message, ClaudeSettings Settings);

/// <summary>
/// Connect / Disconnect Claude Code (plan/13-claude-code-usage.md § Statusline relay, § OpenTelemetry): edits the
/// user's <c>~/.claude/settings.json</c> only when asked, after a backup (<c>settings.json.ddbak</c>), and puts it back
/// on Disconnect. The user's own status line keeps running behind the relay (<c>ddstatus.exe --tee | (theirs)</c>).
/// Telemetry is pointed at the agent only if nothing else configures it. Managed settings are read, never written;
/// <c>.credentials.json</c> is never read.
/// </summary>
public sealed class ClaudeConnector(string? claudeDir = null, IReadOnlyList<string>? managedPaths = null)
{
    public const string RelayFileName = "ddstatus.exe";
    public const string OtlpEndpoint = "http://127.0.0.1:4318";

    /// <summary>What Connect adds to <c>env</c> (logs only: the api_request events carry the cost).</summary>
    public static readonly IReadOnlyDictionary<string, string> TelemetryEnv = new Dictionary<string, string>
    {
        ["CLAUDE_CODE_ENABLE_TELEMETRY"] = "1",
        ["OTEL_LOGS_EXPORTER"] = "otlp",
        ["OTEL_EXPORTER_OTLP_PROTOCOL"] = "http/json",
        ["OTEL_EXPORTER_OTLP_ENDPOINT"] = OtlpEndpoint,
    };

    private static readonly JsonSerializerOptions Write = new() { WriteIndented = true };

    public string ClaudeDir { get; } = claudeDir ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
    public string SettingsPath => Path.Combine(ClaudeDir, "settings.json");
    public string BackupPath => SettingsPath + ".ddbak";

    private readonly IReadOnlyList<string> _managed = managedPaths ??
    [
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "ClaudeCode", "managed-settings.json"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ClaudeCode", "managed-settings.json"),
    ];

    /// <summary>The managed (IT) settings, if any: they win over the user's, so the relay can't go in if they set a status line.</summary>
    public JsonObject? Managed()
    {
        foreach (var p in _managed)
        {
            try { if (File.Exists(p) && JsonNode.Parse(File.ReadAllText(p)) is JsonObject o) return o; }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { }
        }
        return null;
    }

    public bool ManagedStatusLine => Managed()?["statusLine"] is not null;

    /// <summary>Telemetry already goes somewhere (managed settings, or the user's own env): leave it alone.</summary>
    public bool TelemetryConfiguredElsewhere(JsonObject settings, IReadOnlyList<string>? ours) =>
        (Managed()?["env"] as JsonObject)?.Any(p => p.Key.StartsWith("OTEL_", StringComparison.Ordinal) || p.Key == "CLAUDE_CODE_ENABLE_TELEMETRY") == true ||
        (settings["env"] as JsonObject)?.Any(p => (p.Key.StartsWith("OTEL_EXPORTER_OTLP", StringComparison.Ordinal) || p.Key == "OTEL_LOGS_EXPORTER")
            && ours?.Contains(p.Key) != true && p.Value?.ToString() != TelemetryEnv.GetValueOrDefault(p.Key)) == true ||
        !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("OTEL_EXPORTER_OTLP_ENDPOINT"));

    /// <summary>The status line command: the relay alone, or in front of the user's own command.</summary>
    public static string Command(string relayPath, string? previousCommand)
    {
        var relay = "\"" + relayPath.Replace('\\', '/') + "\"";
        return string.IsNullOrWhiteSpace(previousCommand) ? relay : $"{relay} --tee | ({previousCommand})";
    }

    public static bool IsOurs(JsonNode? statusLine) =>
        statusLine?["command"]?.ToString().Contains(RelayFileName, StringComparison.OrdinalIgnoreCase) == true;

    private JsonObject ReadSettings() =>
        File.Exists(SettingsPath)
            ? JsonNode.Parse(File.ReadAllText(SettingsPath), documentOptions: new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject
              ?? throw new InvalidOperationException($"{SettingsPath} isn't a JSON object.")
            : [];

    private void WriteSettings(JsonObject settings)
    {
        Directory.CreateDirectory(ClaudeDir);
        var tmp = SettingsPath + ".ddtmp";
        File.WriteAllText(tmp, settings.ToJsonString(Write));
        File.Move(tmp, SettingsPath, overwrite: true);
    }

    public ConnectResult Connect(ClaudeSettings current, string relayPath)
    {
        if (!File.Exists(relayPath)) return new(false, $"{RelayFileName} isn't installed next to the agent; update the agent from the admin site's package.", current);
        if (ManagedStatusLine)
            return new(false, "Your organisation's managed Claude Code settings set the status line, so the relay can't be added. Usage will show cost only.", current);
        try
        {
            var settings = ReadSettings();
            if (File.Exists(SettingsPath)) File.Copy(SettingsPath, BackupPath, overwrite: true);

            // Already ours (connected before): keep the user's original, recorded then.
            var previous = IsOurs(settings["statusLine"]) ? current.PreviousStatusLine : settings["statusLine"]?.DeepClone() as JsonObject;
            var statusLine = new JsonObject
            {
                ["type"] = "command",
                ["command"] = Command(relayPath, previous?["command"]?.ToString()),
            };
            if (previous?["padding"] is { } padding) statusLine["padding"] = padding.DeepClone();
            settings["statusLine"] = statusLine;

            var added = current.AddedEnv?.ToList() ?? [];
            var note = "";
            if (current.Telemetry)
            {
                if (TelemetryConfiguredElsewhere(settings, current.AddedEnv))
                {
                    note = " Telemetry already goes elsewhere, so it was left alone; spend comes from the status line.";
                }
                else
                {
                    var env = settings["env"] as JsonObject ?? [];
                    foreach (var (k, v) in TelemetryEnv)
                    {
                        if (env[k] is null) added.Add(k);
                        env[k] = v;
                    }
                    settings["env"] = env;
                }
            }
            WriteSettings(settings);
            var next = current with { Connected = true, PreviousStatusLine = previous, AddedEnv = added.Distinct().ToList() };
            return new(true, $"Connected. New Claude Code sessions report to the agent{(previous is null ? "" : "; your own status line still runs")}.{note}", next);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return new(false, $"Couldn't update {SettingsPath}: {ex.Message}", current);
        }
    }

    /// <summary>
    /// Turns the cost events (OpenTelemetry to this agent) on or off. Connected: applied to ~/.claude/settings.json now,
    /// for sessions started after; otherwise remembered for the next Connect. Never touches telemetry set up elsewhere.
    /// </summary>
    public ConnectResult SetTelemetry(ClaudeSettings current, bool on)
    {
        if (!current.Connected)
            return new(true, on ? "Cost events will be set up when you connect." : "Cost events won't be set up when you connect.", current with { Telemetry = on });
        try
        {
            var settings = ReadSettings();
            var env = settings["env"] as JsonObject ?? [];
            var added = current.AddedEnv?.ToList() ?? [];
            if (on)
            {
                if (TelemetryConfiguredElsewhere(settings, current.AddedEnv))
                    return new(true, "Claude Code's telemetry already goes elsewhere, so it was left alone; spend comes from the status line.", current with { Telemetry = true });
                foreach (var (k, v) in TelemetryEnv)
                {
                    if (env[k] is null) added.Add(k);
                    env[k] = v;
                }
                settings["env"] = env;
            }
            else
            {
                foreach (var k in added)
                    if (env[k]?.ToString() == TelemetryEnv.GetValueOrDefault(k)) env.Remove(k);
                added.Clear();
                if (env.Count == 0) settings.Remove("env"); else settings["env"] = env;
            }
            WriteSettings(settings);
            return new(true, on ? "Cost events on, for Claude Code sessions started from now." : "Cost events off, for Claude Code sessions started from now.",
                current with { Telemetry = on, AddedEnv = added.Distinct().ToList() });
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return new(false, $"Couldn't update {SettingsPath}: {ex.Message}", current);
        }
    }

    public ConnectResult Disconnect(ClaudeSettings current)
    {
        try
        {
            var settings = ReadSettings();
            if (IsOurs(settings["statusLine"]))
            {
                if (current.PreviousStatusLine is { } prev) settings["statusLine"] = prev.DeepClone();
                else settings.Remove("statusLine");
            }
            if (settings["env"] is JsonObject env)
            {
                foreach (var k in current.AddedEnv ?? [])
                    if (env[k]?.ToString() == TelemetryEnv.GetValueOrDefault(k)) env.Remove(k);
                if (env.Count == 0) settings.Remove("env");
            }
            WriteSettings(settings);
            return new(true, "Disconnected; your Claude Code settings are as they were.", current with { Connected = false, PreviousStatusLine = null, AddedEnv = null });
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return new(false, $"Couldn't update {SettingsPath}: {ex.Message} (the backup is {BackupPath})", current);
        }
    }
}
